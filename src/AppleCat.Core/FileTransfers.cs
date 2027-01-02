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
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AppleCat.Irc;
using AppleCat.Irc.Dcc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>Where a file between two people stands.</summary>
public enum TransferState
{
    /// <summary>They offer it, and we haven't said whether we want it.</summary>
    Offered,

    /// <summary>It is waiting for them.</summary>
    Waiting,

    /// <summary>It is on its way.</summary>
    Running,

    Done,

    Failed,
}

/// <summary>Who connects to whom when a file goes out.</summary>
public enum FileWay
{
    /// <summary>They connect to us when our address can be reached from everywhere, and otherwise we to them.</summary>
    Automatic,

    /// <summary>They connect to us, which every client can do.</summary>
    Listen,

    /// <summary>We connect to them.</summary>
    Connect,
}

/// <summary>A file that didn't arrive whole, to go on with when it is offered again.</summary>
public sealed class PartialFile
{
    public string Network { get; set; } = "";

    public string Nick { get; set; } = "";

    public string Name { get; set; } = "";

    public long Size { get; set; }

    public string Path { get; set; } = "";
}

/// <summary>A file that goes straight from one person to another.</summary>
public sealed class FileTransfer
{
    private long _moved;

    internal FileTransfer(ChatNetwork network, string nick, string name, long? size, bool isSending) =>
        (Network, Nick, Name, Size, IsSending) = (network, nick, name, size, isSending);

    public ChatNetwork Network { get; }

    public string Nick { get; internal set; }

    public string Name { get; }

    /// <summary>Null when they didn't say.</summary>
    public long? Size { get; }

    public bool IsSending { get; }

    public TransferState State { get; internal set; }

    /// <summary>Where it is on this computer.</summary>
    public string Path { get; internal set; } = "";

    public string Problem { get; internal set; } = "";

    public long Moved
    {
        get => Interlocked.Read(ref _moved);
        internal set => Interlocked.Exchange(ref _moved, value);
    }

    /// <summary>Encrypted on its way.</summary>
    public bool IsSecure { get; init; }

    public int? Percent => Size is > 0 and var size ? (int)Math.Clamp(Moved * 100 / size, 0, 100) : null;

    /// <summary>The whole file is on this computer.</summary>
    public bool IsHere => Path.Length > 0 && (IsSending || State == TransferState.Done);

    public bool IsOver => State is TransferState.Done or TransferState.Failed;

    internal DccMessage? Offer { get; init; }

    /// <summary>What tells our passive offer apart, and the port that we listen on for the other sort.</summary>
    internal string? Token { get; set; }

    internal int Port { get; set; }

    /// <summary>Who connects to whom, once that is known.</summary>
    internal DccWay? Way { get; set; }

    /// <summary>The name in our offer, which is shorter than the file's when that would make the line too long.</summary>
    internal string? OfferedName { get; set; }

    /// <summary>Where they want us to go on from.</summary>
    internal long Start { get; set; }

    internal TaskCompletionSource<long> Resumed { get; } = new();

    internal TaskCompletionSource<DccMessage> Answered { get; } = new();

    internal CancellationTokenSource Stop { get; } = new();

    internal bool StoppedByUser { get; set; }

    internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal int SaidPercent { get; set; }

    internal long SaidAt { get; set; }

    /// <summary>What it is and who with.</summary>
    public string Title => $"{Name} {(IsSending ? "to" : "from")} {Nick}";

    public override string ToString() => $"{Title}, {(IsSecure ? "encrypted, " : "")}" + State switch
    {
        TransferState.Offered => $"offered{(Way is null ? "" : " at " + Way.Place)}, {SizeText}",
        TransferState.Waiting => $"{Way?.Now ?? (IsSending && Token is not null ? "waiting for an answer" : "waiting")}, {SizeText}",
        TransferState.Running => (Percent is { } percent ? $"{percent}% of {SizeText}" : Uploads.Size(Moved)) + (Way is null ? "" : ", " + Way.Now),
        TransferState.Done => (IsSending ? "sent, " : "received, ") + Uploads.Size(Moved),
        _ => Problem,
    };

    internal string SizeText => Size is { } size ? Uploads.Size(size) : "of unknown size";
}

/// <summary>Files that go straight from one person to another, without a server in between.</summary>
public sealed class FileTransfers(ChatApp app)
{
    private const int MostFromOne = 3;
    private const int MostOffers = 20;
    private const int MostKept = 100;
    private const int LongestName = 120;

    /// <summary>In bytes of UTF-8. Linux takes 255, and a number and the ending of a part come on top.</summary>
    private const int MostNameBytes = 240;
    private const string PartEnding = ".part";

    /// <summary>The most to take from those whose files need no asking.</summary>
    private const long MostUnasked = 1_000_000_000;

    /// <summary>The most to take when they don't say how much it is.</summary>
    private const long MostUnknown = 8_000_000_000;

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ConnectWithin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ResumeWithin = TimeSpan.FromSeconds(15);
    private readonly List<FileTransfer> _all = [];

    /// <summary>The newest last.</summary>
    public IReadOnlyList<FileTransfer> All => _all;

    /// <summary>One came, went, or got to another state.</summary>
    public event Action? Changed;

    /// <summary>A file is here, under this path. A system may have to be told that it isn't ours.</summary>
    public event Action<string>? Received;

    /// <summary>Where files go unless the user chose a folder.</summary>
    public string UsualFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public string Folder => app.Preferences.FileFolder.Length > 0 ? app.Preferences.FileFolder : UsualFolder;

    /// <summary>For tests, whose other person is on this computer too.</summary>
    internal bool AllowsThisComputer { get; set; }

    /// <summary>Who may connect to this computer, for files and for direct chats.</summary>
    internal DccArrivals Arrivals { get; } = new(app);

    /// <summary>Whether they connect to us, when we are the one who starts.</summary>
    internal bool Listens(ChatNetwork network) => network.Proxy is null && app.Preferences.FileWay switch
    {
        FileWay.Listen => true,
        FileWay.Connect => false,
        _ => app.Preferences.FileAddress.Length > 0 || IsPublic(network.OwnAddress),
    };

    public FileTransfer? Offered(ChatNetwork network, string nick = "", string name = "") => _all.LastOrDefault(t =>
        t.State == TransferState.Offered && t.Network == network && (nick.Length == 0 || network.Names.Equals(t.Nick, nick))
        && (name.Length == 0 || t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));

    // ---- Receiving.

    /// <summary>Someone's client told ours something about files. Returns what to tell the user, or null for nothing.</summary>
    internal (string Text, bool IsOffer)? Take(ChatNetwork network, CtcpRequestEvent e)
    {
        var nick = e.Sender.Name;
        if (!DccMessage.TryParse(e.Argument, out var message))
        {
            return ($"{nick} sent an invalid DCC request: {Wording.Shorten(Phrases.Plain(e.Argument), 100)}", false);
        }

        switch (message.Kind)
        {
            case DccKind.Chat:
                return app.DirectChats.Take(network, e.Sender, message);
            case DccKind.Resume:
                if (Waiting(t => t.IsSending && !t.Answered.Task.IsCompleted) is { } ours && message.Size <= ours.Size)
                {
                    ours.Start = message.Size!.Value;
                    _ = SendAsync(ours, message with { Kind = DccKind.Accept });
                }

                return null;
            case DccKind.Accept:
                Waiting(t => !t.IsSending)?.Resumed.TrySetResult(message.Size!.Value);
                return null;
            case DccKind.Send when message is { IsPassive: false, Token: not null } && Waiting(t => t.IsSending && t.Token == message.Token) is { } answered:
                answered.Answered.TrySetResult(message);
                return null;
            default:
                return Offer(network, nick, message, e.Account);
        }

        FileTransfer? Waiting(Func<FileTransfer, bool> fits) => _all.LastOrDefault(t => t.State == TransferState.Waiting && t.Network == network
            && network.Names.Equals(t.Nick, nick) && fits(t) && (message.Token is { } token && t.Token is not null ? t.Token == token : t.Port == message.Port));
    }

    private (string Text, bool IsOffer)? Offer(ChatNetwork network, string nick, DccMessage message, string? account)
    {
        var transfer = new FileTransfer(network, nick, SafeName(message.Name), message.Size, isSending: false)
        {
            Offer = message,
            Token = message.Token,
            Port = message.Port,
            IsSecure = message.IsSecure,
            Way = message.IsPassive ? null : DccWay.To(message),
        };
        // The same again means that the first one is no good any more.
        _all.RemoveAll(t => t.State == TransferState.Offered && t.Network == network && network.Names.Equals(t.Nick, nick) && t.Name == transfer.Name);
        var waiting = _all.Where(t => t.State == TransferState.Offered).ToList();
        if (waiting.Count >= MostOffers || waiting.Count(t => t.Network == network && network.Names.Equals(t.Nick, nick)) >= MostFromOne)
        {
            return ($"{nick} offered {transfer.Name}, refused: too many pending files", false);
        }

        Add(transfer);
        var what = $"{transfer.Name}, {transfer.SizeText}{(transfer.IsSecure ? ", encrypted" : "")}{DccWay.Doubt(message)}";
        if (account is not null && transfer.Size <= MostUnasked && network.Config.TrustedSenders.Contains(account, StringComparer.OrdinalIgnoreCase))
        {
            _ = network.WatchAsync(AcceptAsync(transfer));
            return ($"{nick} sends you {what}", true);
        }

        return ($"{nick} offers you {what}", true);
    }

    public Task<bool> AcceptAsync(FileTransfer transfer) => AcceptAsync(transfer, startsOver: false);

    internal async Task<bool> AcceptAsync(FileTransfer transfer, bool startsOver)
    {
        if (transfer is not { State: TransferState.Offered, Offer: { } offer })
        {
            return false;
        }

        if (!offer.IsPassive && !AllowsThisComputer && DccWay.WhyNot(offer) is { } why)
        {
            return Fail(transfer, why);
        }

        FileStream? file = null;
        var partial = startsOver ? null : Known(transfer);
        try
        {
            if (offer.IsPassive && transfer.Network.Proxy is not null)
            {
                return Fail(transfer, "They want to connect to this computer, which can't be done through a proxy.");
            }

            To(transfer, TransferState.Waiting);
            Directory.CreateDirectory(Folder);
            file = partial is not null ? new FileStream(partial.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 65536, useAsync: true) : Create(transfer.Name);
            transfer.Path = file.Name;
            if (partial is not null)
            {
                if (await AskForRestAsync(transfer, offer, file.Length) is not { } start)
                {
                    await file.DisposeAsync();
                    return Fail(transfer, $"{transfer.Nick} didn't say whether they can go on with {transfer.Name}. What you have of it stays. "
                        + $"When it's offered again, /dcc get -new {transfer.Nick} {transfer.Name} starts a new file beside it");
                }

                file.Position = start;
                transfer.Moved = start;
            }

            Stream connection = offer.IsPassive
                ? await ListenAsync(transfer, offer with { Size = transfer.Size }, ConnectWithin)
                : await ConnectAsync(transfer.Network, transfer.Nick, offer, transfer.Stop.Token);
            transfer.Way = transfer.Way! with { IsConnected = true };
            await using (connection = await SecureAsync(transfer, connection, hasListened: offer.IsPassive))
            {
                To(transfer, TransferState.Running);
                var previous = file.Length;
                await DccConnection.ReceiveAsync(connection, file, transfer.Size, MostUnknown, offer.IsTurbo, n =>
                {
                    // A peer can begin a little earlier. Leave the old part intact until the first write succeeds.
                    if (previous > n)
                    {
                        file.SetLength(n);
                    }

                    previous = 0;
                    transfer.Moved = n;
                }, transfer.Stop.Token);
            }

            transfer.Moved = file.Length;
            await file.DisposeAsync();
            if (transfer.Moved == 0)
            {
                throw new IOException("No data received.");
            }

            // All of it is here, and from now on it stays, whatever goes wrong.
            var part = file.Name;
            file = null;
            Forget(partial);
            var path = await FinishAsync(part, transfer.Name, transfer.Stop.Token);
            transfer.Path = path ?? part;
            app.Notify(Received, listener => listener(transfer.Path));
            To(transfer, TransferState.Done);
            Tell(transfer, path is null ? $"Received {transfer.Name} from {transfer.Nick}, but it can't be given that name. It is here: {part}"
                : transfer.Size is null ? $"Received {Uploads.Size(transfer.Moved)} of {transfer.Name}. Its size wasn't told"
                : $"Received {transfer.Name} from {transfer.Nick}", SoundEvent.DccDone);
            return true;
        }
        catch (Exception e) when (IsTrouble(e))
        {
            return Broke(transfer, e, await Keep(transfer, file, partial));
        }
        finally
        {
            transfer.Closed.TrySetResult();
        }
    }

    /// <summary>Where to go on from. Without an answer we don't know which bytes would come.</summary>
    private async Task<long?> AskForRestAsync(FileTransfer transfer, DccMessage offer, long have)
    {
        if (!await SendAsync(transfer, offer with { Kind = DccKind.Resume, Size = have }))
        {
            return null;
        }

        try
        {
            var from = await transfer.Resumed.Task.WaitAsync(ResumeWithin, app.Clock, transfer.Stop.Token);
            return from <= have ? from : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public void Decline(FileTransfer transfer)
    {
        if (transfer.State == TransferState.Offered)
        {
            _all.Remove(transfer);
            _ = transfer.Network.SendAsync("NOTICE", transfer.Nick, $"\u0001DCC REJECT SEND {transfer.Offer!.Name.Replace('\u0001', ' ')}\u0001");
            app.Notify(Changed, static listener => listener());
        }
    }

    /// <summary>They don't want what we offered.</summary>
    internal bool Declined(ChatNetwork network, string nick, string name)
    {
        var waiting = _all.Where(t => t is { IsSending: true, State: TransferState.Waiting } && t.Network == network && network.Names.Equals(t.Nick, nick)).ToList();
        if (waiting.Count == 0)
        {
            return false;
        }

        if (waiting.Count > 1)
        {
            // The name as it appeared in the offer.
            waiting.RemoveAll(t => string.Concat((t.OfferedName ?? t.Name).Select(c => c == '"' || char.IsControl(c) ? '_' : c)) != name);
        }

        if (waiting is not [var transfer])
        {
            network.Tell(null, LineKind.Info, Levels.Dcc, $"{nick} declined a file");
            return true;
        }

        transfer.Problem = "Declined.";
        transfer.Stop.Cancel();
        return true;
    }

    /// <summary>Someone isn't on the network, or has left it. Whatever needs them to answer or to connect is over.</summary>
    internal void Gone(ChatNetwork network, string nick, string why)
    {
        foreach (var transfer in _all.Where(t => t is { State: TransferState.Waiting, Way: not { IsOurs: true }, Problem.Length: 0 } && t.Network == network && network.Names.Equals(t.Nick, nick)).ToList())
        {
            transfer.Problem = why;
            transfer.Stop.Cancel();
        }

        app.DirectChats.Gone(network, nick, why);
    }

    // ---- Sending.

    /// <summary>Offers a file to someone, and sends it when they want it.</summary>
    public async Task<bool> OfferAsync(ChatNetwork network, string nick, string path, bool? isSecure = null)
    {
        if (!network.IsConnected)
        {
            app.Announcer.Answer("Not connected");
            return false;
        }

        FileTransfer? transfer = null;
        try
        {
            path = Uploads.PathOf(path);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            if (file.Length == 0)
            {
                app.Announcer.Answer("There is nothing in that file");
                return false;
            }

            transfer = new FileTransfer(network, nick, Path.GetFileName(path), file.Length, isSending: true) { Path = path, State = TransferState.Waiting, IsSecure = isSecure ?? app.Preferences.EncryptsDcc };
            Add(transfer);
            app.Announcer.Answer($"Offering {transfer.Name}, {transfer.SizeText}, to {nick}{(transfer.IsSecure ? ", encrypted" : "")}");
            var offer = new DccMessage { Kind = DccKind.Send, Name = transfer.Name, Port = 0, Size = transfer.Size, IsSecure = transfer.IsSecure };
            var listens = Listens(network);
            Stream connection;
            if (listens)
            {
                connection = await ListenAsync(transfer, offer, AnswerWithin);
            }
            else
            {
                transfer.Token = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
                if (!await SendAsync(transfer, offer with { Token = transfer.Token }))
                {
                    throw new IOException("The offer didn't go out.");
                }

                var answer = await transfer.Answered.Task.WaitAsync(AnswerWithin, app.Clock, transfer.Stop.Token);
                transfer.Way = DccWay.To(answer);
                app.Notify(Changed, static listener => listener());
                connection = await ConnectAsync(network, transfer.Nick, answer, transfer.Stop.Token);
            }

            transfer.Way = transfer.Way! with { IsConnected = true };
            await using (connection = await SecureAsync(transfer, connection, listens))
            {
                transfer.Moved = file.Position = transfer.Start;
                To(transfer, TransferState.Running);
                await DccConnection.SendAsync(connection, file, n => transfer.Moved = n, transfer.Stop.Token);
            }

            To(transfer, TransferState.Done);
            Tell(transfer, $"Sent {transfer.Name} to {nick}", SoundEvent.DccDone);
            return true;
        }
        catch (Exception e) when (IsTrouble(e))
        {
            if (transfer is null)
            {
                app.Announcer.Answer(e.Message);
                return false;
            }

            return Broke(transfer, e);
        }
        finally
        {
            transfer?.Closed.TrySetResult();
        }
    }

    /// <summary>Encrypts the connection when that was agreed on, and tells what both people can compare.</summary>
    private static async Task<Stream> SecureAsync(FileTransfer transfer, Stream connection, bool hasListened)
    {
        if (!transfer.IsSecure)
        {
            return connection;
        }

        var (secure, fingerprint) = await DccConnection.SecureAsync(connection, hasListened, transfer.Stop.Token);
        transfer.Network.Tell(null, LineKind.Info, Levels.Dcc,
            $"{transfer.Title}: nobody is in between if {transfer.Nick} sees the same fingerprint: {DirectChats.Grouped(fingerprint)}", isSaid: false);
        return secure;
    }

    /// <summary>Lets them connect to us, and tells them where.</summary>
    private async Task<NetworkStream> ListenAsync(FileTransfer transfer, DccMessage offer, TimeSpan patience)
    {
        var (listener, way) = await OpenDoorAsync(transfer.Network, transfer.IsSending, transfer.Stop.Token);
        using var _ = listener;
        if (transfer.IsSending)
        {
            transfer.Port = way.Port;
        }

        transfer.Way = way;
        app.Notify(Changed, static listener => listener());
        if (!await SendAsync(transfer, offer with { Address = way.Address, Port = way.Port }))
        {
            throw new IOException("The offer didn't go out.");
        }

        TellWaiting(transfer.Network, transfer.Nick, way);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(transfer.Stop.Token);
        limit.CancelAfter(patience);
        try
        {
            var (connection, note) = await Arrivals.WaitAsync(transfer.Network, transfer.Nick, transfer.IsSending ? null : offer.Address, way.Address!, $"for {transfer.Name}",
                transfer.IsSending ? $"/dcc send {transfer.Nick} with the same file" : "taking it when it is offered again", listener, limit.Token);
            if (note.Length > 0)
            {
                transfer.Network.Tell(null, LineKind.Info, Levels.Dcc, $"{transfer.Name} {(transfer.IsSending ? "goes to" : "comes from")} someone at {note}", place: RoutePlace.ServerAndCurrent);
            }

            return connection;
        }
        catch (OperationCanceledException) when (!transfer.Stop.IsCancellationRequested)
        {
            throw new IOException(way.NobodyCame(transfer.Nick, patience, transfer.IsSending));
        }
    }

    // ---- For both, and for direct chats.

    /// <summary>Connects to where they said. An <see cref="IOException"/> says in words what went wrong, and where.</summary>
    internal async Task<NetworkStream> ConnectAsync(ChatNetwork network, string nick, DccMessage to, CancellationToken stop)
    {
        if (!AllowsThisComputer && DccWay.WhyNot(to) is { } why)
        {
            throw new IOException(why);
        }

        var way = DccWay.To(to);
        network.Tell(null, LineKind.Info, Levels.Dcc, $"Connecting to {nick} at {way.Place}{(DccWay.IsLocal(way.Address) ? ", which only works inside the same network" : "")}", isSaid: false);
        try
        {
            return await DccConnection.OpenAsync(to.Address!, to.Port, network.Proxy, network.LocalAddress, stop);
        }
        catch (Exception e) when (e is IOException or SocketException)
        {
            // Only now, so that the server isn't asked about everyone whose file arrives.
            var shown = e is not ProxyException && DccWay.CodeOf(e) is not null ? await Arrivals.ShownAsync(network, nick, way.Address!.AddressFamily).WaitAsync(stop) : [];
            throw new IOException(way.Problem(e, nick, shown));
        }
    }

    /// <summary>Listens for them, and finds out what they have to be told. Nothing was sent yet.</summary>
    internal async Task<(DccDoor Door, DccWay Way)> OpenDoorAsync(ChatNetwork network, bool isOurOffer, CancellationToken stop)
    {
        var (address, source) = await AddressToTellAsync(network, isOurOffer).WaitAsync(stop);
        var door = DccDoor.Open(app.Preferences.FilePorts);
        return (door, new DccWay(address, door.Port, source));
    }

    internal static void TellWaiting(ChatNetwork network, string nick, DccWay way) =>
        network.Tell(null, LineKind.Info, Levels.Dcc, $"Waiting for {nick} to connect to {way.Place}, {way.Meaning}", isSaid: false);

    public void Stop(FileTransfer transfer)
    {
        if (transfer.State == TransferState.Offered)
        {
            Decline(transfer);
        }
        else if (!transfer.IsOver && !transfer.Stop.IsCancellationRequested)
        {
            transfer.StoppedByUser = true;
            transfer.Stop.Cancel();
        }
    }

    internal async Task StopAllAsync(ChatNetwork? network = null)
    {
        var active = _all.Where(t => (network is null || network == t.Network) && t.State is TransferState.Waiting or TransferState.Running).ToList();
        foreach (var transfer in active)
        {
            transfer.Stop.Cancel();
        }

        try
        {
            await Task.WhenAll(active.Select(t => t.Closed.Task)).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException e)
        {
            app.Report(e);
        }
    }

    /// <summary>Takes those that are over off the list.</summary>
    public void Clear()
    {
        _all.RemoveAll(t => t.IsOver);
        app.Notify(Changed, static listener => listener());
    }

    internal void Renamed(ChatNetwork network, string old, string now)
    {
        foreach (var transfer in _all.Where(t => t.Network == network && !t.IsOver && network.Names.Equals(t.Nick, old)))
        {
            transfer.Nick = now;
        }
    }

    /// <summary>Says now and then how far a big file is.</summary>
    internal void Tick()
    {
        foreach (var transfer in _all)
        {
            if (transfer is { State: TransferState.Running, Percent: < 100 and var percent } && percent / 25 > transfer.SaidPercent / 25
                && app.Clock.GetElapsedTime(transfer.SaidAt) >= TimeSpan.FromSeconds(10))
            {
                (transfer.SaidAt, transfer.SaidPercent) = (app.Clock.GetTimestamp(), percent);
                var text = $"{transfer.Name}: {percent}%";
                if (app.Quiet.WhyNotSpeech(transfer.Nick, isPrivate: true) is { } why)
                {
                    app.Hearing.NotSpoken(null, text, why);
                }
                else
                {
                    app.Announcer.Problem(text);
                }
            }
        }
    }

    internal static bool IsTrouble(Exception e) => e is IOException or SocketException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or OperationCanceledException or TimeoutException or CryptographicException or System.Security.SecurityException;

    private void Add(FileTransfer transfer)
    {
        _all.Add(transfer);
        while (_all.Count > MostKept && _all.Find(t => t.IsOver) is { } old)
        {
            _all.Remove(old);
        }

        app.Notify(Changed, static listener => listener());
        app.Extensions.OnFile(transfer);
    }

    private void To(FileTransfer transfer, TransferState state)
    {
        transfer.State = state;
        (transfer.SaidAt, transfer.SaidPercent) = (app.Clock.GetTimestamp(), transfer.Percent ?? 0);
        app.Notify(Changed, static listener => listener());
        app.Extensions.OnFile(transfer);
    }

    /// <param name="transfer">What came to nothing.</param>
    /// <param name="e">Why.</param>
    /// <param name="left">What became of the part that was here, as the rest of a sentence.</param>
    private bool Broke(FileTransfer transfer, Exception e, string left = "")
    {
        var isStopped = e is OperationCanceledException && transfer.Problem.Length == 0;
        return Fail(transfer, (transfer.Problem.Length > 0 ? transfer.Problem : isStopped ? "Stopped"
            : e is TimeoutException ? DccWay.NoAnswer(transfer.Nick, AnswerWithin) : DccWay.Ended(e, transfer.Nick, transfer.Way)) + left, isStopped, left);
    }

    private bool Fail(FileTransfer transfer, string problem, bool isStopped = false, string left = "")
    {
        transfer.Problem = problem;
        To(transfer, TransferState.Failed);
        if (isStopped)
        {
            app.Announcer.Answer($"{transfer.Title} stopped{left}");
        }
        else
        {
            Tell(transfer, $"{transfer.Title} failed. {problem}", SoundEvent.DccFailed);
        }

        return false;
    }

    private void Tell(FileTransfer transfer, string text, SoundEvent sound)
    {
        transfer.Network.Tell(null, sound == SoundEvent.DccFailed ? LineKind.Error : LineKind.Info, Levels.Dcc, text, isSaid: false, place: RoutePlace.ServerAndCurrent);
        if (!app.Quiet.Holds(transfer.Nick, isPrivate: true) && (sound == SoundEvent.DccFailed || !app.Quiet.SystemMutesSpeech))
        {
            app.Announcer.Problem(text);
        }

        app.Alert(AlertKind.File, transfer.Network.Server, text, isProblem: sound == SoundEvent.DccFailed);
        app.Sound(sound, null);
    }

    private static Task<bool> SendAsync(FileTransfer transfer, DccMessage message)
    {
        // The server puts our nick, user and host before the line and cuts its end, where the port and the size are.
        var network = transfer.Network;
        var encoding = network.SendEncoding;
        var room = network.Rules.LineLength - 2 - encoding.GetByteCount(network.Nick) - 80;
        string Body() => $"\u0001DCC {message}\u0001";
        while (encoding.GetByteCount($"PRIVMSG {transfer.Nick} :{Body()}") - room is > 0 and var over
            && Cut(message.Name, Encoding.UTF8.GetByteCount(message.Name) - over) is var shorter && shorter.Length < message.Name.Length)
        {
            message = message with { Name = shorter };
        }

        if (transfer.IsSending)
        {
            transfer.OfferedName = message.Name;
        }

        return network.SendAsync("PRIVMSG", transfer.Nick, Body());
    }

    /// <summary>A range such as 5000-5010, or one port.</summary>
    public static (int Lowest, int Highest)? Ports(string text)
    {
        var parts = text.Split('-', StringSplitOptions.TrimEntries);
        return parts.Length is 1 or 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var lowest)
            && int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var highest)
            && lowest >= 1024 && highest <= 65535 && lowest <= highest ? (lowest, highest) : null;
    }

    /// <summary>
    /// The address that others are told to connect to. One that can't work isn't given: an
    /// <see cref="IOException"/> says what to set then.
    /// </summary>
    private async Task<(IPAddress Address, DccSource Source)> AddressToTellAsync(ChatNetwork network, bool isOurOffer)
    {
        if (IPAddress.TryParse(app.Preferences.FileAddress, out var set))
        {
            set = DccDoor.Plain(set);
            return AllowsThisComputer || DccMessage.WhyNot(set, 5000) is null ? (set, DccSource.Setting)
                : throw new IOException($"{set} in file_address isn't an address that others can connect to. /set file_address takes the address of your router");
        }

        // With a bouncer or a tunnel on this computer, our end of the connection leads everyone to their own computer.
        var own = network.OwnAddress is { } end && (AllowsThisComputer || !IPAddress.IsLoopback(DccDoor.Plain(end))) ? DccDoor.Plain(end) : null;

        // Some clients only know IPv4. An address that the user chose isn't left for another one.
        var address = own is not null && (own.AddressFamily == AddressFamily.InterNetwork || network.LocalAddress is not null) ? own : FindOldAddress() ?? own
            ?? throw new IOException("This computer's address isn't known. /set file_address gives it");
        if (AllowsThisComputer || !DccWay.IsLocal(address))
        {
            return (address, DccSource.Computer);
        }

        // For someone on a bouncer, the server shows the address of that.
        var isBouncer = network.Config.Bouncer != BouncerKind.None || network.FoundBouncer != BouncerKind.None;
        return !isBouncer && await Arrivals.ShownAsync(network, network.Nick, address.AddressFamily, address) is [var shown, ..]
            ? (shown, shown.Equals(address) ? DccSource.Computer : DccSource.Server)
            : throw new IOException($"Nobody outside your network can connect to {address}, this computer's address, and the server doesn't show the one of your router. "
                + $"/set file_address takes that address, and /set file_ports the ports that the router passes on to this computer{(isOurOffer ? ". Or /set file_connection connect has AppleCat connect to them" : "")}");
    }

    /// <summary>For tests, which can't know the address of the computer that they run on.</summary>
    internal Func<IPAddress?> FindOldAddress { get; set; } = OldAddress;

    /// <summary>The IPv4 address that this computer uses to get out. Finding it sends nothing.</summary>
    private static IPAddress? OldAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(new IPAddress([192, 0, 2, 1]), 9);
            return (socket.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>Whether everyone can reach it, as far as that can be told from the address.</summary>
    internal static bool IsPublic(IPAddress? address)
    {
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        // Even a public IPv6 address is mostly behind a router that lets nobody in.
        return address?.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes() is [var a, var b, ..]
            && a is not (0 or 10 or 127 or >= 224) && (a, b) is not ((192, 168) or (169, 254) or (172, >= 16 and <= 31) or (100, >= 64 and <= 127));
    }

    // ---- The files.

    /// <summary>A name that is only a name: no folder, nothing that hides what it is, and nothing that a system refuses.</summary>
    internal static string SafeName(string offered)
    {
        var name = new StringBuilder();
        foreach (var rune in offered[(offered.LastIndexOfAny(['/', '\\']) + 1)..].EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            {
                name.Append(rune.IsAscii && ":*?\"<>|".Contains((char)rune.Value, StringComparison.Ordinal) ? "_" : rune.ToString());
            }
        }

        // Windows drops dots and spaces at the end, and has names for devices, whatever their ending.
        var clean = name.ToString().Trim().TrimEnd('.', ' ');
        if (clean.Length == 0)
        {
            return "file";
        }

        var stem = clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && !char.IsAsciiLetter(stem[^1])))
        {
            clean = "_" + clean;
        }

        return Cut(clean, MostNameBytes);
    }

    /// <summary>A name that isn't too long for a disk or a line, with its ending.</summary>
    private static string Cut(string name, int mostBytes)
    {
        bool IsFine(string text) => text.Length <= LongestName && Encoding.UTF8.GetByteCount(text) <= mostBytes;
        if (IsFine(name))
        {
            return name;
        }

        var ending = Path.GetExtension(name) is { Length: <= 17 } found && Encoding.UTF8.GetByteCount(found) < mostBytes ? found : "";

        // Not in the middle of an emoji or an accented letter.
        var stem = name[..^ending.Length];
        var length = StringInfo.ParseCombiningCharacters(stem).LastOrDefault(at => at + ending.Length <= LongestName && IsFine(stem[..at] + ending));
        stem = stem[..length].TrimEnd('.', ' ');
        return (stem.Length > 0 ? stem : "file") + ending;
    }

    /// <summary>Until all of it is there, it has a name that nothing opens by mistake.</summary>
    private FileStream Create(string name)
    {
        for (var number = 1; ; number++)
        {
            try
            {
                return new FileStream(Path.Combine(Folder, Numbered(name, number) + PartEnding), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 65536, useAsync: true);
            }
            catch (IOException) when (number < 1000 && File.Exists(Path.Combine(Folder, Numbered(name, number) + PartEnding)))
            {
                // Another one is on its way, or was.
            }
        }
    }

    /// <summary>
    /// Gives a file that is here the name it has. Another program, such as a virus scanner, can hold on to it
    /// for a moment. Null when it still can't be done after a few seconds.
    /// </summary>
    private async Task<string?> FinishAsync(string part, string name, CancellationToken stop)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return Finish(part, name);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries == 10)
                {
                    return null;
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), app.Clock, stop);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }
    }

    private static string Finish(string part, string name)
    {
        var folder = Path.GetDirectoryName(part)!;
        for (var number = 1; ; number++)
        {
            var path = Path.Combine(folder, Numbered(name, number));
            try
            {
                File.Move(part, path, overwrite: false);
                return path;
            }
            catch (IOException) when (number < 1000 && Path.Exists(path))
            {
                // What is there stays.
            }
        }
    }

    private static string Numbered(string name, int number) =>
        number == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({number.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(name)}";

    private PartialFile? Known(FileTransfer transfer)
    {
        app.Settings.PartialFiles.RemoveAll(p => !File.Exists(p.Path));
        return transfer.Size is { } size ? app.Settings.PartialFiles.Find(p => p.Network == transfer.Network.Config.Id && p.Size == size && p.Name == transfer.Name
            && transfer.Network.Names.Equals(p.Nick, transfer.Nick) && new FileInfo(p.Path).Length is > 0 and var have && have < size
            && !_all.Exists(t => t != transfer && !t.IsOver && t.Path == p.Path)) : null;
    }

    private void Forget(PartialFile? partial)
    {
        if (partial is not null && app.Settings.PartialFiles.Remove(partial))
        {
            app.SaveSoon();
        }
    }

    /// <summary>
    /// Keeps what came of a file that broke off, and what was here before. Of a new one that the user stopped,
    /// nothing stays. Returns what to tell of that, as the rest of a sentence.
    /// </summary>
    private async Task<string> Keep(FileTransfer transfer, FileStream? file, PartialFile? partial)
    {
        if (file is null)
        {
            return "";
        }

        try
        {
            await file.DisposeAsync();
            var have = new FileInfo(file.Name) is { Exists: true } info ? info.Length : 0;
            if (have > 0 && have >= transfer.Size)
            {
                Forget(partial);
                return $". All of it is here: {file.Name}";
            }

            if (partial is not null)
            {
                return transfer.StoppedByUser ? ". What you have of it stays, to go on with when it's offered again" : "";
            }

            if (transfer.StoppedByUser || transfer.Size is not { } size || have == 0)
            {
                File.Delete(file.Name);
                return have == 0 ? "" : transfer.StoppedByUser ? ". What had arrived was deleted" : ". What had arrived was deleted, because its size wasn't told";
            }

            app.Settings.PartialFiles.Add(new PartialFile { Network = transfer.Network.Config.Id, Nick = transfer.Nick, Name = transfer.Name, Size = size, Path = file.Name });
            app.SaveSoon();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            app.Report(e);
        }

        return "";
    }
}
