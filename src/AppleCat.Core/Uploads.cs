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

/// <summary>Sends files to where a server keeps them, and hands out the links.</summary>
public sealed class Uploads(ChatApp app)
{
    private readonly List<Upload> _running = [];

    public IReadOnlyList<Upload> Running => _running;

    /// <summary>
    /// A file is at the server, and this is its link. A window puts it in the message box, so that
    /// words can go with it. Without anyone here, it is sent as it is.
    /// </summary>
    public event Action<Conversation, string>? Finished;

    public Task<bool> SendFileAsync(Conversation where, string path)
    {
        Stream content;
        try
        {
            path = PathOf(path);
            content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            app.Announcer.Answer(e.Message);
            return Task.FromResult(false);
        }

        return SendAsync(where, content, Path.GetFileName(path));
    }

    /// <summary>Sends a long text as a file, for one link in place of many messages.</summary>
    public Task<bool> SendTextAsync(Conversation where, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return SendAsync(where, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))), "text.txt");
    }

    /// <summary>Several lines as one, with a space between them.</summary>
    public static string JoinLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Sends what is in a stream, and closes it.</summary>
    public async Task<bool> SendAsync(Conversation where, Stream content, string name)
    {
        await using var _ = content;
        var network = where.Network;
        if (!network.CanUpload)
        {
            app.Announcer.Answer(network.IsConnected ? "This server doesn't support file uploads" : "Not connected");
            return false;
        }

        using var stop = new CancellationTokenSource();
        var upload = new Upload(where, name, content.Length, content, stop) { SaidAt = app.Clock.GetTimestamp() };
        _running.Add(upload);
        app.Announcer.Answer($"Sending {name}, {Size(content.Length)}");
        Uri link;
        try
        {
            link = await network.UploadAsync(content, name, MimeUtility.GetMimeMapping(name), stop.Token);
        }
        catch (OperationCanceledException)
        {
            app.Announcer.Answer($"{name} wasn't sent");
            return false;
        }
        catch (NotConnectedException)
        {
            app.Announcer.Problem($"{name} wasn't sent: not connected");
            return false;
        }
        catch (RequestFailedException e)
        {
            app.Announcer.Problem($"{name} wasn't sent. {e.Message}"
                + (e.Code == "UNTRUSTED_HOST" ? " If you trust it, add it with /network set upload_hosts" : ""));
            app.Sound(SoundEvent.SendFailed, null);
            return false;
        }
        catch (IOException e)
        {
            app.Announcer.Problem($"{name} wasn't sent. {e.Message}");
            return false;
        }
        finally
        {
            _running.Remove(upload);
        }

        if (Finished is { } finished)
        {
            finished(where, link.AbsoluteUri);
            return true;
        }

        return where.IsTalk ? await app.AsUserAsync(() => network.SayAsync(where, link.AbsoluteUri)) : Told();

        bool Told()
        {
            app.Announcer.Answer(link.AbsoluteUri);
            return true;
        }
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
