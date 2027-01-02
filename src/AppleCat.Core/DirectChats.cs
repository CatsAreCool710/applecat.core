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
using AppleCat.Irc;
using AppleCat.Irc.Dcc;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

public enum DirectChatState
{
    /// <summary>They ask for one, and we haven't said whether we want it.</summary>
    Offered,

    /// <summary>We asked, or it is being connected.</summary>
    Waiting,
    Open,
    Over,
}

/// <summary>A conversation that goes straight to someone's computer, without a server in between.</summary>
public sealed class DirectChat
{
    internal DirectChat(ChatNetwork network, IrcSource source, bool isSecure) => (Network, Source, IsSecure) = (network, source, isSecure);

    public ChatNetwork Network { get; }

    public string Nick => Source.Name;

    /// <summary>Encrypted on its way.</summary>
    public bool IsSecure { get; }

    public DirectChatState State { get; internal set; }

    /// <summary>When it is encrypted: what both people have to see the same of, to know that nobody is in between.</summary>
    public string Fingerprint { get; internal set; } = "";

    /// <summary>What its conversation is called.</summary>
    public string Name => DirectChats.Sign + Nick;

    internal IrcSource Source { get; set; }

    internal DccMessage? Offer { get; init; }

    internal string? Token { get; set; }

    /// <summary>From where they came, when that doesn't show that it is them.</summary>
    internal string From { get; set; } = "";

    /// <summary>Why it came to nothing, when somebody said so.</summary>
    internal string Problem { get; set; } = "";

    /// <summary>Who connects to whom, once that is known.</summary>
    internal DccWay? Way { get; set; }

    internal DirectChat? Earlier { get; set; }

    /// <summary>Ends when it is known who may connect to us. Until then someone can be waiting at the door.</summary>
    internal Task Looked { get; set; } = Task.CompletedTask;

    internal DccChat? Line { get; set; }

    internal TaskCompletionSource<DccMessage> Answered { get; } = new();

    internal CancellationTokenSource Stop { get; } = new();

    public override string ToString() => $"{(IsSecure ? "Encrypted direct" : "Direct")} chat with {Nick}, " + State switch
    {
        DirectChatState.Offered => "offered" + (Way is null ? "" : " at " + Way.Place),
        DirectChatState.Waiting => Way?.Now ?? (Offer is null && Token is not null ? "waiting for an answer" : "waiting"),
        DirectChatState.Open => "open" + (Way is null ? "" : ", " + Way.Now),
        _ => "ended",
    };
}

/// <summary>Conversations straight between two people, which is called DCC CHAT.</summary>
public sealed class DirectChats(ChatApp app)
{
    /// <summary>What the names of these conversations start with. No nick or channel can.</summary>
    public const string Sign = "=";

    private const int MostOffers = 20;

    /// <summary>More than anyone can read. What comes faster has to wait, so that it can't keep the program busy.</summary>
    private const int MostAtOnce = 60;

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ConnectWithin = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SendWithin = TimeSpan.FromSeconds(20);
    private readonly List<DirectChat> _all = [];

    /// <summary>Those that are offered, waiting or open.</summary>
    public IReadOnlyList<DirectChat> All => _all;

    /// <summary>One came, went, or got to another state.</summary>
    public event Action? Changed;

    public static bool IsName(string name) => name.Length > 1 && name.StartsWith(Sign, StringComparison.Ordinal);

    /// <summary>
    /// What is said there is encrypted, was so, or is going to be. One that is gone could have been.
    /// Whatever they offer beside it says nothing about the one there is.
    /// </summary>
    internal bool IsSecret(ChatNetwork network, string? name) => name is not null && IsName(name) && With(network, name[Sign.Length..]) is not { IsSecure: false, State: not DirectChatState.Offered };

    /// <summary>The one with someone: that which is open or waited for, before one that they only offer.</summary>
    public DirectChat? With(ChatNetwork network, string nick)
    {
        bool Fits(DirectChat c) => c.Network == network && network.Names.Equals(c.Nick, nick);
        return _all.LastOrDefault(c => c.State != DirectChatState.Offered && Fits(c)) ?? _all.LastOrDefault(Fits);
    }

    /// <summary>The newest that someone offers.</summary>
    public DirectChat? Offered(ChatNetwork network, string nick = "") =>
        _all.LastOrDefault(c => c.State == DirectChatState.Offered && c.Network == network && (nick.Length == 0 || network.Names.Equals(c.Nick, nick)));

    /// <summary>Someone's client told ours something about a chat. Returns what to tell the user, or null for nothing.</summary>
    internal (string Text, bool IsOffer)? Take(ChatNetwork network, IrcSource sender, DccMessage message)
    {
        var known = With(network, sender.Name);
        // Both accepted passive offers. Use just one answer, the same one on both sides.
        if (message is { IsPassive: false, Token: not null } && known?.Earlier is { } earlier
            && earlier.Token == message.Token && earlier.IsSecure == message.IsSecure)
        {
            if (string.CompareOrdinal(network.Nick, sender.Name) < 0 && earlier.State == DirectChatState.Waiting)
            {
                earlier.Answered.TrySetResult(message);
            }

            return null;
        }

        if (message is { IsPassive: false, Token: not null } && known is { State: DirectChatState.Waiting, Token: { } token } && token == message.Token && known.IsSecure == message.IsSecure)
        {
            known.Answered.TrySetResult(message);
            return null;
        }

        if (!message.Name.Equals("chat", StringComparison.OrdinalIgnoreCase))
        {
            return ($"{sender.Name} asked for a direct connection of a kind that AppleCat doesn't have", false);
        }

        // The same again means that the first one is no good any more.
        _all.RemoveAll(c => c.State == DirectChatState.Offered && c.Network == network && network.Names.Equals(c.Nick, sender.Name));
        if (_all.Count(c => c.State == DirectChatState.Offered) >= MostOffers)
        {
            return ($"{sender.Name} asked for a direct chat, refused: too many are waiting", false);
        }

        Add(new DirectChat(network, sender, message.IsSecure) { Offer = message, Way = message.IsPassive ? null : DccWay.To(message) });
        return ($"{sender.Name} asks for {(message.IsSecure ? "an encrypted" : "a")} direct chat. To accept, type /dcc chat {sender.Name}. You will see each other's address{DccWay.Doubt(message)}", true);
    }

    /// <summary>Starts one with someone: accepts theirs if they asked, or else asks them.</summary>
    public async Task<bool> StartAsync(ChatNetwork network, string nick, bool? isSecure = null)
    {
        ArgumentNullException.ThrowIfNull(network);
        var known = With(network, nick);
        if (known is { State: DirectChatState.Waiting, Offer: null })
        {
            known = Offered(network, nick) ?? known;
        }

        switch (known?.State)
        {
            case DirectChatState.Open when network.Find(known.Name) is { } open:
                app.Current = open;
                return true;
            case DirectChatState.Offered when isSecure == true && !known.IsSecure:
                app.Announcer.Problem($"{nick} offers a chat that isn't encrypted. /dcc chat {nick} takes it as it is, /dcc close chat {nick} refuses it");
                return false;
            case DirectChatState.Offered:
                return await AcceptAsync(known);
            case DirectChatState.Waiting:
                app.Announcer.Answer($"{nick} hasn't answered yet");
                return false;
        }

        if (!network.IsConnected)
        {
            app.Announcer.Answer("Not connected");
            return false;
        }

        if (network.Names.Equals(nick, network.Nick) || nick.Length == 0 || network.Rules.IsChannel(nick))
        {
            app.Announcer.Answer("A direct chat needs the nick of another person");
            return false;
        }

        var chat = new DirectChat(network, new IrcSource(nick), isSecure ?? app.Preferences.EncryptsDcc) { State = DirectChatState.Waiting };
        Add(chat);
        app.Announcer.Answer($"Asking {nick} for {(chat.IsSecure ? "an encrypted" : "a")} direct chat");
        return await ConnectAsync(chat, async () =>
        {
            var offer = new DccMessage { Kind = DccKind.Chat, Name = "chat", Port = 0, IsSecure = chat.IsSecure };
            if (app.Files.Listens(network))
            {
                return (await ListenAsync(chat, offer, AnswerWithin), true);
            }

            chat.Token = RandomNumberGenerator.GetInt32(1, int.MaxValue).ToString(CultureInfo.InvariantCulture);
            if (!await SendAsync(chat, offer with { Token = chat.Token }))
            {
                throw new IOException("The question didn't go out.");
            }

            var answer = await chat.Answered.Task.WaitAsync(AnswerWithin, app.Clock, chat.Stop.Token);
            chat.Way = DccWay.To(answer);
            return (await app.Files.ConnectAsync(network, chat.Nick, answer, chat.Stop.Token), false);
        }, asked: null);
    }

    public async Task<bool> AcceptAsync(DirectChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        if (chat is not { State: DirectChatState.Offered, Offer: { } offer })
        {
            return false;
        }

        var asked = app.IsUserActing ? app.CommandNow?.Asked ?? app.Ask() : null;
        var other = With(chat.Network, chat.Nick);
        if (other is { State: DirectChatState.Waiting, Offer: null })
        {
            chat.Earlier = other;
        }

        chat.State = DirectChatState.Waiting;
        Changed?.Invoke();
        return await ConnectAsync(chat, async () =>
        {
            if (chat.Earlier is { } earlier && (earlier.Token is null || !offer.IsPassive))
            {
                // When both asked at once, give one listener a head start. If they
                // haven't accepted too, we still need to connect to theirs.
                if (earlier.Token is null && (offer.IsPassive || string.CompareOrdinal(chat.Network.Nick, chat.Nick) < 0))
                {
                    // Theirs may have connected already, and is let in once their address is known.
                    await earlier.Looked.WaitAsync(chat.Stop.Token);
                    await Task.Delay(TimeSpan.FromSeconds(1), app.Clock, chat.Stop.Token);
                }

                Withdraw(earlier);
            }

            if (!offer.IsPassive)
            {
                return (await app.Files.ConnectAsync(chat.Network, chat.Nick, offer, chat.Stop.Token), false);
            }

            return chat.Network.Proxy is null ? (await ListenAsync(chat, offer, ConnectWithin), true)
                : throw new IOException("They want to connect to this computer, which can't be done through a proxy.");
        }, asked);
    }

    /// <summary>Hangs up, declines what they asked for, or takes back what we did.</summary>
    public void Close(DirectChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        if (chat.State == DirectChatState.Offered)
        {
            chat.State = DirectChatState.Over;
            _all.Remove(chat);
            _ = chat.Network.SendAsync("NOTICE", chat.Nick, "\u0001DCC REJECT CHAT chat\u0001");
            Changed?.Invoke();
            return;
        }

        if (chat.State == DirectChatState.Waiting)
        {
            if (Offered(chat.Network, chat.Nick) is { } offer)
            {
                Close(offer);
            }

            if (chat.Earlier is { } earlier)
            {
                Withdraw(earlier);
            }
        }

        chat.Stop.Cancel();
    }

    private void Withdraw(DirectChat chat)
    {
        if (chat.State is DirectChatState.Waiting or DirectChatState.Offered)
        {
            Forget(chat);
            chat.Stop.Cancel();
        }
    }

    /// <summary>They don't want what we asked for.</summary>
    internal bool Declined(ChatNetwork network, string nick)
    {
        if (With(network, nick) is not { State: DirectChatState.Waiting } chat)
        {
            return false;
        }

        chat.Problem = "They declined.";
        chat.Stop.Cancel();
        return true;
    }

    /// <summary>As in <see cref="FileTransfers.Gone"/>.</summary>
    internal void Gone(ChatNetwork network, string nick, string why)
    {
        foreach (var chat in _all.Where(c => c is { State: DirectChatState.Waiting, Way: not { IsOurs: true }, Problem.Length: 0 } && c.Network == network && network.Names.Equals(c.Nick, nick)).ToList())
        {
            chat.Problem = why;
            chat.Stop.Cancel();
        }
    }

    internal async Task<bool> SayAsync(ChatNetwork network, string name, string text, MessageKind kind)
    {
        if (With(network, name[Sign.Length..]) is not { State: DirectChatState.Open, Line: { } line } chat)
        {
            app.Announcer.Answer($"Not sent, because the direct chat isn't open. Type /dcc chat {name[Sign.Length..]} to start it");
            return false;
        }

        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(chat.Stop.Token);
            limit.CancelAfter(SendWithin);
            await line.SayAsync(text, kind == MessageKind.Action, limit.Token);
        }
        catch (Exception e) when (FileTransfers.IsTrouble(e) || e is ObjectDisposedException)
        {
            // Part of it may have gone out, and more after that would make no sense to them.
            await chat.Stop.CancelAsync();
            app.Announcer.Answer("Not sent, because the direct chat was cut off");
            return false;
        }

        foreach (var one in lines)
        {
            Hear(chat, one, kind, isOwn: true);
        }

        return lines.Length > 0;
    }

    internal void Renamed(ChatNetwork network, string old, string now)
    {
        foreach (var chat in _all.Where(c => c.Network == network && network.Names.Equals(c.Nick, old)))
        {
            chat.Source = chat.Source with { Name = now };
        }
    }

    internal void StopAll(ChatNetwork? network = null)
    {
        foreach (var chat in _all.Where(c => network is null || c.Network == network).ToList())
        {
            chat.Stop.Cancel();
        }
    }

    private async Task<bool> ConnectAsync(DirectChat chat, Func<Task<(NetworkStream Connection, bool HasListened)>> connect, AskedFrom? asked)
    {
        var hasOpened = false;
        try
        {
            var (plain, hasListened) = await connect();
            Stream connection = plain;
            chat.Way = chat.Way! with { IsConnected = true };
            if (chat.IsSecure)
            {
                (connection, chat.Fingerprint) = await DccConnection.SecureAsync(plain, hasListened, chat.Stop.Token);
            }

            await using var line = new DccChat(connection, chat.Network.SendEncoding, chat.Network.FallbackEncoding);
            chat.Stop.Token.ThrowIfCancellationRequested();
            chat.Line = line;
            hasOpened = true;
            Opened(chat, asked);
            await ListenAsync(chat, line);
            Ended(chat, "");
            return true;
        }
        catch (Exception e) when (FileTransfers.IsTrouble(e))
        {
            var isStopped = e is OperationCanceledException && chat.Problem.Length == 0;
            if (hasOpened)
            {
                Ended(chat, isStopped ? "" : DccWay.Ended(e, chat.Nick, chat.Way));
                return true;
            }

            if (chat.State == DirectChatState.Over)
            {
                return false;
            }

            if (chat.Earlier is { } earlier)
            {
                Withdraw(earlier);
            }

            Forget(chat);
            var problem = chat.Problem.Length > 0 ? chat.Problem : e is TimeoutException ? DccWay.NoAnswer(chat.Nick, AnswerWithin) : DccWay.Ended(e, chat.Nick, chat.Way);
            if (isStopped)
            {
                app.Announcer.Answer($"The direct chat with {chat.Nick} was canceled");
            }
            else
            {
                Tell(chat, LineKind.Error, $"No direct chat with {chat.Nick}. {problem}", SoundEvent.DccFailed);
            }

            return false;
        }
        finally
        {
            Forget(chat);
        }
    }

    private void Opened(DirectChat chat, AskedFrom? asked)
    {
        chat.State = DirectChatState.Open;
        if (chat.Earlier is { } earlier)
        {
            Withdraw(earlier);
        }
        else if (With(chat.Network, chat.Nick) is { } other && other.Earlier == chat)
        {
            Withdraw(other);
        }
        else if (Offered(chat.Network, chat.Nick) is { } offer)
        {
            Withdraw(offer);
        }

        var where = chat.Network.OpenChat(chat.Name);
        where.IsIn = true;
        if (asked?.CanGo(where) == true)
        {
            app.Current = where;
        }

        chat.Network.TellIn(where, where, LineKind.Info, Levels.Dcc, $"The {(chat.IsSecure ? "encrypted " : "")}direct chat with {chat.Nick} is open{(chat.From.Length > 0 ? $", with someone at {chat.From}" : "")}", null, isSaid: true);
        if (chat.IsSecure)
        {
            chat.Network.TellIn(where, where, LineKind.Info, Levels.Dcc,
                $"Nobody is in between if {chat.Nick} sees the same fingerprint: {Grouped(chat.Fingerprint)}", null, isSaid: false);
        }

        app.Sound(SoundEvent.DccDone, null, from: chat.Nick, isPrivate: true);
        Changed?.Invoke();
    }

    private void Ended(DirectChat chat, string problem)
    {
        Forget(chat);
        if (chat.Network.Find(chat.Name) is { } where)
        {
            where.IsIn = false;
            chat.Network.TellIn(where, where, problem.Length > 0 ? LineKind.Error : LineKind.Info, Levels.Dcc,
                $"The direct chat with {chat.Nick} ended{(problem.Length > 0 ? ". " + problem : "")}", null, isSaid: true);
        }
    }

    private async Task ListenAsync(DirectChat chat, DccChat line)
    {
        var (since, count) = (app.Clock.GetTimestamp(), 0);
        while (await line.ReadAsync(chat.Stop.Token) is var (text, isAction))
        {
            if (text.Length > 0)
            {
                Hear(chat, text, isAction ? MessageKind.Action : MessageKind.Message, isOwn: false);
            }

            if (app.Clock.GetElapsedTime(since) > TimeSpan.FromSeconds(1))
            {
                (since, count) = (app.Clock.GetTimestamp(), 0);
            }
            else if (++count >= MostAtOnce)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), chat.Stop.Token);
                count = 0;
            }
        }
    }

    private static void Hear(DirectChat chat, string text, MessageKind kind, bool isOwn) => chat.Network.HearDirect(new MessageEvent
    {
        Time = chat.Network.Present,
        Sender = isOwn ? new IrcSource(chat.Network.Nick) : chat.Source,
        Conversation = chat.Name,
        Text = text,
        Kind = kind == MessageKind.Action ? kind : MessageKind.Message,
        IsOwn = isOwn,
        IsEncrypted = chat.IsSecure,
    });

    /// <summary>Lets them connect to us, and tells them where.</summary>
    private async Task<NetworkStream> ListenAsync(DirectChat chat, DccMessage offer, TimeSpan patience)
    {
        var isOurs = chat.Offer is null;
        var (listener, way) = await app.Files.OpenDoorAsync(chat.Network, isOurs, chat.Stop.Token);
        using var _ = listener;
        chat.Way = way;
        Changed?.Invoke();
        if (!await SendAsync(chat, offer with { Address = way.Address, Port = way.Port }))
        {
            throw new IOException("The question didn't go out.");
        }

        FileTransfers.TellWaiting(chat.Network, chat.Nick, way);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(chat.Stop.Token);
        limit.CancelAfter(patience);
        try
        {
            (var connection, chat.From) = await app.Files.Arrivals.WaitAsync(chat.Network, chat.Nick, offer.Address, way.Address!, "for the direct chat", $"/dcc close chat {chat.Nick} and then /dcc chat {chat.Nick}", listener, limit.Token, looking => chat.Looked = looking);
            return connection;
        }
        catch (OperationCanceledException) when (!chat.Stop.IsCancellationRequested)
        {
            throw new IOException(way.NobodyCame(chat.Nick, patience, isOurs));
        }
    }

    private static Task<bool> SendAsync(DirectChat chat, DccMessage message) =>
        chat.Network.SendAsync("PRIVMSG", chat.Nick, $"\u0001DCC {message}\u0001");

    private void Tell(DirectChat chat, LineKind kind, string text, SoundEvent sound)
    {
        chat.Network.Tell(null, kind, Levels.Dcc, text, isSaid: false, place: RoutePlace.ServerAndCurrent);
        if (!app.Quiet.Holds(chat.Nick, isPrivate: true))
        {
            app.Announcer.Problem(text);
        }

        app.Sound(sound, null);
    }

    private void Add(DirectChat chat)
    {
        _all.Add(chat);
        Changed?.Invoke();
    }

    private void Forget(DirectChat chat)
    {
        chat.State = DirectChatState.Over;
        chat.Line = null;
        if (_all.Remove(chat))
        {
            Changed?.Invoke();
        }
    }

    /// <summary>In groups of four, which are easier to compare by ear and by eye.</summary>
    internal static string Grouped(string fingerprint) => string.Join(' ', fingerprint.Chunk(4).Select(c => new string(c)));
}
