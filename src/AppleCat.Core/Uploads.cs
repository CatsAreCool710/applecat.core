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

using System.Globalization;
using AppleCat.Irc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;
using MimeMapping;

namespace AppleCat.Core;

/// <summary>A file on its way to the server.</summary>
public sealed class Upload(Conversation where, string name, long size, Stream content, CancellationTokenSource stop)
{
    public Conversation Where { get; } = where;

    public string Name { get; } = name;

    public long Size { get; } = size;

    /// <summary>The text from the message box, or null for a file.</summary>
    public string? Text { get; internal init; }

    /// <summary>How much of it went out, in percent.</summary>
    public int Percent
    {
        get
        {
            try
            {
                return Size == 0 ? 100 : (int)Math.Clamp(content.Position * 100 / Size, 0, 100);
            }
            catch (ObjectDisposedException)
            {
                return 100;
            }
        }
    }

    internal long SaidAt { get; set; }

    internal int SaidPercent { get; set; }

    public void Stop() => stop.Cancel();
}

/// <summary>A file that wasn't sent for what is hidden in it, or as nobody can tell what is.</summary>
/// <param name="Where">Where it was meant to go.</param>
/// <param name="Name">What the file is called.</param>
/// <param name="Why">The reason, as a part of a sentence without its end, such as for a question.</param>
public sealed record HeldBackFile(Conversation Where, string Name, string Why)
{
    internal Func<Stream> Open { get; init; } = () => Stream.Null;

    internal string Description { get; init; } = "";
}

/// <summary>Sends files to where a server keeps them, and hands out the links.</summary>
public sealed class Uploads(ChatApp app)
{
    /// <summary>How long a site may take for a whole file.</summary>
    private static readonly TimeSpan SiteWithin = TimeSpan.FromMinutes(30);

    private readonly List<Upload> _running = [];

    public IReadOnlyList<Upload> Running => _running;

    /// <summary>Ask before closing when these texts would be lost. Others come back in the message box.</summary>
    public IReadOnlyList<Upload> UnsavedTexts => [.. _running.Where(u => u.Text is not null && !CanKeep(u))];

    private bool CanKeep(Upload upload)
    {
        var where = upload.Where;
        return upload.Text is { } text && app.SavesSettings && app.Networks.Contains(where.Network)
            && app.Settings.Networks.Contains(where.Network.Config) && where.Network.CanKeepDraft(where, text);
    }

    // Only the copy for the disk. A chat closed and opened again while sending mustn't have the text twice.
    internal void KeepDrafts(Settings saved)
    {
        for (var i = _running.Count - 1; i >= 0; i--)
        {
            var upload = _running[i];
            if (upload.Text is not { } text || !CanKeep(upload))
            {
                continue;
            }

            var where = upload.Where;
            var conversations = saved.Networks[app.Settings.Networks.IndexOf(where.Network.Config)].Conversations;
            var config = conversations.Find(c => where.Network.Names.Equals(c.Name, where.Name));
            if (config is null)
            {
                config = new ConversationConfig { Name = where.Name };
                conversations.Add(config);
            }

            config.Draft = config.Draft.Length > 0 ? text + "\n" + config.Draft : text;
            config.IsDraftTyped = false;
        }
    }

    /// <summary>
    /// A file is at the server, and this is its link. A window puts it in the message box, so that
    /// words can go with it. Without anyone here, it is sent as it is.
    /// </summary>
    public event Action<Conversation, string>? Finished;

    /// <param name="where">Where the link goes.</param>
    /// <param name="path">The file.</param>
    /// <param name="keepsHidden">A picture goes with all that is hidden in it, whatever the setting says.</param>
    /// <param name="tellsNotEncrypted">In an encrypted chat it is said that the file itself isn't encrypted. For when nobody was asked about that.</param>
    /// <param name="description">What a picture shows, which goes before its link.</param>
    public async Task<bool> SendFileAsync(Conversation where, string path, bool keepsHidden = false, bool tellsNotEncrypted = false, string description = "")
    {
        Stream content;
        try
        {
            path = PathOf(path);
            content = Open(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            app.Announcer.Answer(e.Message);
            return false;
        }

        var name = Path.GetFileName(path);
        return keepsHidden ? await SendAsync(where, content, name, cleanedFrom: null, tellsNotEncrypted, description: description)
            : await SendCheckedAsync(where, content, name, () => Open(path), tellsNotEncrypted, description);
    }

    /// <summary>Sends a picture and puts the description before its link.</summary>
    public Task<bool> SendFileAsync(Conversation where, string path, string description) => SendFileAsync(where, path, keepsHidden: false, description: description);

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>
    /// The last file that wasn't sent for what is hidden in it, so that the user can say that it may go. Null when
    /// there is none, and once it was sent as it is.
    /// </summary>
    public HeldBackFile? HeldBack { get; private set; }

    /// <summary>What to say before a file goes, where <see cref="IsEncryptedChat"/>. The same words are in the questions of windows.</summary>
    public const string NotEncrypted = "The file itself isn't encrypted, and the site can see it";

    /// <summary>Whether what is said there is encrypted, is about to be, or was until one of the two ended that. Files never are.</summary>
    public static bool IsEncryptedChat(Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        return where.IsEncrypted || (where.Kind == ConversationKind.Chat && where.Network.Otr.StateOf(where.Name) != OtrState.Off);
    }

    /// <summary>Sends <see cref="HeldBack"/> as it is.</summary>
    /// <param name="where">Where the link goes.</param>
    /// <param name="tellsNotEncrypted">As for <see cref="SendFileAsync"/>.</param>
    public async Task<bool> SendHeldBackAsync(Conversation where, bool tellsNotEncrypted = false)
    {
        if (HeldBack is not { } file)
        {
            app.Announcer.Answer("No file was held back. Type the path of one after -keep");
            return false;
        }

        Stream content;
        try
        {
            content = file.Open();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Announcer.Answer(e.Message);
            return false;
        }

        var isSent = await SendAsync(where, content, file.Name, cleanedFrom: null, tellsNotEncrypted, description: file.Description);
        if (isSent && ReferenceEquals(HeldBack, file))
        {
            HeldBack = null;
        }

        return isSent;
    }

    private async Task<bool> SendCheckedAsync(Conversation where, Stream content, string name, Func<Stream> open, bool tellsNotEncrypted = false, string description = "")
    {
        if (!app.Preferences.CleansPictures)
        {
            return await SendAsync(where, content, name, cleanedFrom: null, tellsNotEncrypted, description: description);
        }

        CheckedFile file;
        try
        {
            file = await Task.Run(() => HiddenData.Check(content, name));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await content.DisposeAsync();
            app.Announcer.Answer(e.Message);
            return false;
        }

        if (file is { Clean: null, Trouble: null })
        {
            return await SendAsync(where, content, name, cleanedFrom: null, tellsNotEncrypted, description: description);
        }

        await content.DisposeAsync();
        if (file.Clean is { } clean)
        {
            return await SendAsync(where, new MemoryStream(clean), PictureNames.WithoutDate(name), cleanedFrom: name, tellsNotEncrypted, description: description);
        }

        HeldBack = new(where, name, file.Trouble!.Replace($". {HiddenData.AsItIs}", "", StringComparison.Ordinal)) { Open = open, Description = description };
        app.Announcer.Problem($"{name} wasn't sent: {file.Trouble}");
        return false;
    }

    /// <summary>Sends a long text as a file, for one link in place of many messages.</summary>
    public Task<bool> SendTextAsync(Conversation where, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SendAsync(where, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))), "text.txt", cleanedFrom: null, text: text);
    }

    /// <summary>Puts a long text on the paste site in the settings, which everyone with the link can read.</summary>
    public Task<bool> PasteAsync(Conversation where, string text) => PasteAsync(where, text, isFile: false);

    private async Task<bool> PasteAsync(Conversation where, string text, bool isFile)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(text);
        if (app.PasteSite is not { } site)
        {
            app.Announcer.Answer(PasteSite.NeedsKey(app.Preferences.PasteSite) ? $"{PasteSite.WithKey} needs a key from your account there. /set paste_key takes it"
                : "There is no paste site. /set paste_site takes one");
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            app.Announcer.Answer("There is no text in it");
            return false;
        }

        var draft = isFile ? null : text;
        text = text.ReplaceLineEndings("\n");
        await using var content = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
        return await SendAsync(where, content, "The text", async stop =>
        {
            using var own = new SocketsHttpHandler { UseCookies = false };
            using var web = Web(where.Network, own);
            return await site.SendAsync(web, text, stop);
        }, text: draft);
    }

    /// <summary>Puts a text file there.</summary>
    public async Task<bool> PasteFileAsync(Conversation where, string path)
    {
        const long Longest = 1_000_000;
        try
        {
            path = PathOf(path);
            if (new FileInfo(path).Length > Longest)
            {
                app.Announcer.Answer($"{Path.GetFileName(path)} is too long. Up to {Size(Longest)} can go there");
                return false;
            }

            var text = await File.ReadAllTextAsync(path);
            if (text.Contains('\0', StringComparison.Ordinal))
            {
                app.Announcer.Answer($"{Path.GetFileName(path)} isn't a text file. /upload sends other files");
                return false;
            }

            return await PasteAsync(where, text, isFile: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            app.Announcer.Answer(e.Message);
            return false;
        }
    }

    /// <summary>Several lines as one, with a space between them.</summary>
    public static string JoinLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The upload site of the user's own, where the server takes no files.</summary>
    internal Uri? SiteFor(ChatNetwork network) =>
        network is { IsConnected: true, CanUpload: false } && Uri.TryCreate(app.Preferences.UploadSite.Trim(), UriKind.Absolute, out var own) && own.Scheme == "https" ? own : null;

    /// <summary>Where files from a network go, to ask before: the network, or a site.</summary>
    public string Place(ChatNetwork network)
    {
        ArgumentNullException.ThrowIfNull(network);
        return SiteFor(network)?.Host ?? network.Title;
    }

    /// <summary>Sends a picture that was pasted, without what is hidden in it when the user wants that.</summary>
    public async Task<bool> SendPictureAsync(Conversation where, byte[] picture, string name)
    {
        ArgumentNullException.ThrowIfNull(picture);
        Stream Open() => new MemoryStream(picture, writable: false);
        return await SendCheckedAsync(where, Open(), name, Open);
    }

    /// <summary>Sends what is in a stream, and closes it.</summary>
    public Task<bool> SendAsync(Conversation where, Stream content, string name) => SendAsync(where, content, name, cleanedFrom: null);

    /// <summary>Sends a picture in a stream, with the description before its link.</summary>
    public Task<bool> SendAsync(Conversation where, Stream content, string name, string description) => SendAsync(where, content, name, cleanedFrom: null, description: description);

    private async Task<bool> SendAsync(Conversation where, Stream content, string name, string? cleanedFrom, bool tellsNotEncrypted = false, string? text = null, string description = "")
    {
        await using var _ = content;
        var network = where.Network;
        var site = SiteFor(network);
        if (!network.CanUpload && site is null)
        {
            app.Announcer.Answer(!network.IsConnected ? "Not connected"
                : app.Preferences.UploadSite.Trim().Length > 0 ? "upload_site has to be an address that starts with https" : "This server doesn't support file uploads");
            return false;
        }

        return await SendAsync(where, content, name, stop => site is null
            ? network.UploadAsync(content, name, MimeUtility.GetMimeMapping(name), stop) : ToSiteAsync(network, site, content, name, stop), cleanedFrom, tellsNotEncrypted, text, description);
    }

    private async Task<bool> SendAsync(Conversation where, Stream content, string name, Func<CancellationToken, Task<Uri>> send, string? cleanedFrom = null, bool tellsNotEncrypted = false, string? text = null, string description = "")
    {
        var network = where.Network;
        using var stop = new CancellationTokenSource();
        var upload = new Upload(where, name, content.Length, content, stop) { SaidAt = app.Clock.GetTimestamp(), Text = text };
        _running.Add(upload);
        if (text is not null)
        {
            app.SaveSoon();
        }

        app.Announcer.Answer($"Sending {(cleanedFrom is null || cleanedFrom == name ? name : $"{cleanedFrom} as {name}")}{(cleanedFrom is null ? "" : " without its hidden data")}, {Size(content.Length)}{(tellsNotEncrypted && IsEncryptedChat(where) ? ". " + NotEncrypted : "")}");
        Uri link;
        try
        {
            link = await send(stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            app.Announcer.Answer($"{name} wasn't sent");
            return false;
        }
        catch (OperationCanceledException)
        {
            app.Announcer.Problem($"{name} wasn't sent. It took longer than {SiteWithin.TotalMinutes:0} minutes");
            return false;
        }
        catch (NotConnectedException)
        {
            app.Announcer.Problem($"{name} wasn't sent: not connected");
            return false;
        }
        catch (RequestFailedException e) when (e.Certificate is { } certificate)
        {
            network.FileRefused(certificate);
            app.Announcer.Problem($"{name} wasn't sent. {certificate.Host} has another certificate for files than the one that you trust. The buffer of {network.Title} says how to trust it as well");
            app.Sound(SoundEvent.SendFailed, null);
            return false;
        }
        catch (RequestFailedException e)
        {
            app.Announcer.Problem($"{name} wasn't sent. {e.Message}"
                + (e.Code == "UNTRUSTED_HOST" ? " If you trust it, add it with /network set upload_hosts" : ""));
            app.Sound(SoundEvent.SendFailed, null);
            return false;
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            app.Announcer.Problem($"{name} was sent, but the answer of the site is too long to look for the link");
            return false;
        }
        catch (Exception e) when (e is IOException or HttpRequestException)
        {
            app.Announcer.Problem($"{name} wasn't sent. {e.Message}");
            return false;
        }
#pragma warning disable CA1031 // The caller needs a result to put the text back in the message box.
        catch (Exception e)
#pragma warning restore CA1031
        {
            app.Report(e);
            app.Announcer.Problem($"{name} wasn't sent");
            return false;
        }
        finally
        {
            _running.Remove(upload);
            if (text is not null)
            {
                app.SaveSoon();
            }
        }

        app.Sound(SoundEvent.UploadDone, null);
        var line = string.IsNullOrWhiteSpace(description) ? link.AbsoluteUri : $"{description.Trim().ReplaceLineEndings(" ")} {link.AbsoluteUri}";
        if (where.IsClosed)
        {
            if ((app.Networks.Contains(network) ? network.Server : app.Current) is { } stillOpen)
            {
                app.Reply(stillOpen, line);
                return true;
            }

            return Told();
        }

        if (Finished is { } finished)
        {
            finished(where, line);
            return true;
        }

        return where.IsTalk ? await app.AsUserAsync(() => network.SayAsync(where, line)) : Told();

        bool Told()
        {
            app.Announcer.Answer(line);
            return true;
        }
    }

    /// <summary>Sends a file as the forms of web pages do. The answer is the link, or a page or data with it in it.</summary>
    private async Task<Uri> ToSiteAsync(ChatNetwork network, Uri site, Stream content, string name, CancellationToken stop)
    {
        using var own = new SocketsHttpHandler { UseCookies = false };
        using var web = Web(network, own);
        using var file = new StreamContent(content);
        file.Headers.ContentType = new(MimeUtility.GetMimeMapping(name));
        using var form = new MultipartFormDataContent { { file, app.Preferences.UploadField.Trim() is { Length: > 0 } field ? field : "file", name } };
        using var answer = await web.PostAsync(site, form, stop);
        CheckStays(answer, site.Host);
        var text = await WebText.ReadAsync(answer.Content, stop);
        if (!answer.IsSuccessStatusCode)
        {
            throw new IOException($"{site.Host} says {(int)answer.StatusCode} {answer.ReasonPhrase}");
        }

        return LinkIn(text) ?? throw new IOException($"{site.Host} gave no link");
    }

    /// <summary>Throws when a site wants a file or a text to be sent to another address, and names that.</summary>
    internal static void CheckStays(HttpResponseMessage answer, string site)
    {
        if ((int)answer.StatusCode is >= 300 and < 400)
        {
            throw new IOException(answer.Headers.Location is { } place
                ? $"{site} sends AppleCat on to {Wording.Shorten(place.ToString(), 200)}, which isn't followed" : $"{site} sends AppleCat on to another address, which isn't followed");
        }
    }

    /// <summary>The first link in what a site answers: a page, data, or only the link.</summary>
    internal static Uri? LinkIn(string text) =>
        Links.Find(text[..Math.Min(text.Length, 20000)].Replace("\\/", "/", StringComparison.Ordinal).Replace('"', ' '), Irc.Protocol.ServerRules.Default).Where(l => !l.IsChannel)
            .Select(l => new Uri(l.Target)).FirstOrDefault(l => l.Scheme is "http" or "https");

    internal HttpClient Web(ChatNetwork network, SocketsHttpHandler own)
    {
        if (network.Proxy is { } proxy)
        {
            own.Proxy = LinkPreviews.Through(proxy);
        }
        else if (network.LocalAddress is { } from)
        {
            own.ConnectCallback = async (to, stop) => await LocalConnection.OpenAsync(to.DnsEndPoint.Host, to.DnsEndPoint.Port, from, stop);
        }

        // The file, or the text with its key, is meant for this site and no other.
        own.AllowAutoRedirect = false;
        var web = Download.Client(app.WebHandler ?? own);
        web.Timeout = SiteWithin;
        web.MaxResponseContentBufferSize = 1_000_000;
        return web;
    }

    /// <summary>Says now and then how far a big file is.</summary>
    internal void Tick()
    {
        foreach (var upload in _running)
        {
            var percent = upload.Percent;
            if (app.Clock.GetElapsedTime(upload.SaidAt) >= TimeSpan.FromSeconds(10) && percent > upload.SaidPercent && percent < 100)
            {
                (upload.SaidAt, upload.SaidPercent) = (app.Clock.GetTimestamp(), percent);
                app.Announcer.Problem($"{upload.Name}: {percent}%");
            }
        }
    }

    /// <summary>A path as it was typed. One that doesn't start at a drive starts at the user's own folder.</summary>
    internal static string PathOf(string typed) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), typed.StartsWith("~/", StringComparison.Ordinal) || typed.StartsWith("~\\", StringComparison.Ordinal) ? typed[2..] : typed);

    public static string Size(long bytes) => bytes switch
    {
        < 1000 => Wording.Count((int)bytes, "byte", "bytes"),
        < 1_000_000 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1000d:0.#} KB"),
        < 1_000_000_000 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1_000_000d:0.#} MB"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1_000_000_000d:0.##} GB"),
    };
}
