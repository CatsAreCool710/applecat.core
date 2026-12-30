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
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AppleCat.Core;

/// <summary>A key that someone used with us, and whether we made sure that it is theirs.</summary>
public sealed record OtrFingerprint(string Fingerprint, bool IsVerified);

/// <summary>What became of an Off-the-Record conversation, or of proving who is who in it.</summary>
internal enum OtrNews
{
    Started,
    EndedByThem,
    NotEncrypted,
    Resent,
    Unreadable,

    /// <summary>They said something in a conversation that we don't have.</summary>
    Missed,
    Error,
    NewFingerprint,
    AskedForAnswer,
    AskedForSecret,
    Verified,
    AnsweredThem,
    NotVerified,
    VerifyingStopped,
}

internal sealed record OtrHappened(OtrNews News, string Text = "");

/// <summary>
/// libotr for one network of ours: its key, and the people we talk with. It only turns text into
/// lines and back. What to answer, what to show and what to save is up to <see cref="Otr"/>. People
/// go by names that stay the same when their nicks change, and never leave this computer.
/// </summary>
internal sealed unsafe class OtrEngine : IDisposable
{
    private const string Account = "me";
    private const string Protocol = "irc";
    private const int FingerprintLength = 20;

    // Other people's programs show these, so they are the words that OTR programs usually have.
    private static readonly byte* CantEncrypt = Fixed("Error occurred encrypting message.");
    private static readonly byte* NotPrivate = Fixed("You sent encrypted data to someone who wasn't expecting it.");
    private static readonly byte* CantRead = Fixed("You transmitted an unreadable encrypted message.");
    private static readonly byte* Malformed = Fixed("You transmitted a malformed data message.");

    private readonly Lock _lock = new();
    private readonly LibOtr.Callbacks* _callbacks;
    private readonly GCHandle _self;
    private readonly Func<string, int> _longest;
    private readonly List<string> _lines = [];
    private readonly List<OtrHappened> _news = [];
    private readonly Dictionary<string, uint> _askers = [];
    private nint _state;

    /// <summary>What libotr calls it. After closing there is none, and libotr would end the whole program over that.</summary>
    private nint State
    {
        get
        {
            ObjectDisposedException.ThrowIf(_state == 0, this);
            return _state;
        }
    }

    /// <summary>The longest line that can go to someone, by their name here.</summary>
    public OtrEngine(string key, uint instance, Func<string, int> longest)
    {
        if (!LibOtr.IsAvailable)
        {
            throw new InvalidOperationException("libotr isn't there.");
        }

        _longest = longest;
        _state = LibOtr.CreateUserState();
        _self = GCHandle.Alloc(this, GCHandleType.Weak);
        _callbacks = (LibOtr.Callbacks*)NativeMemory.AllocZeroed((nuint)sizeof(LibOtr.Callbacks));
        *_callbacks = new LibOtr.Callbacks
        {
            Policy = &Policy,
            CreateKey = &CreateKey,
            IsLoggedIn = &IsLoggedIn,
            Inject = &Inject,
            NewFingerprint = &NewFingerprint,
            WriteFingerprints = &WriteFingerprints,
            GoneSecure = &GoneSecure,
            StillSecure = &StillSecure,
            LongestMessage = &LongestMessage,
            ErrorText = &ErrorText,
            FreeErrorText = &FreeErrorText,
            Smp = &Smp,
            Message = &Message,
            CreateInstance = &CreateInstance,
            SetTimer = &SetTimer,
        };
        if (!LibOtr.IsWhole(key) || !LibOtr.UseKey(State, key) || Fingerprint is null || !LibOtr.UseInstance(State, Account, Protocol, instance))
        {
            Free();
            GC.SuppressFinalize(this);
            throw new InvalidOperationException("The Off-the-Record key can't be read.");
        }
    }

    ~OtrEngine() => Free();

    /// <summary>What libotr wants to be called again for, or null. It then throws old keys away.</summary>
    public TimeSpan? PollEvery { get; private set; }

    /// <summary>The fingerprint of our own key.</summary>
    public string? Fingerprint
    {
        get
        {
            var hash = stackalloc byte[FingerprintLength];
            lock (_lock)
            {
                return LibOtr.OwnFingerprint(State, hash, Account, Protocol) is null ? null : Hex(hash);
            }
        }
    }

    /// <summary>Makes a key for the constructor. Takes up to a few seconds, on any thread.</summary>
    public static string MakeKey() => LibOtr.MakeKey(Account, Protocol);

    /// <summary>Tells it which keys someone used before.</summary>
    public void Know(string name, IEnumerable<OtrFingerprint> fingerprints)
    {
        lock (_lock)
        {
            var context = LibOtr.FindContext(State, name, Account, Protocol, 0, 1, out _, 0, 0);
            foreach (var known in fingerprints)
            {
                if (context is not null && Convert.FromHexString(known.Fingerprint.Replace(" ", "", StringComparison.Ordinal)) is { Length: FingerprintLength } hash)
                {
                    LibOtr.SetTrust(LibOtr.FindFingerprint(context, hash, 1, out _), known.IsVerified ? "verified" : "");
                }
            }
        }
    }

    public ImmutableArray<OtrFingerprint> Known(string name)
    {
        lock (_lock)
        {
            var context = LibOtr.FindContext(State, name, Account, Protocol, 0, 0, out _, 0, 0);
            var known = ImmutableArray.CreateBuilder<OtrFingerprint>();
            for (var one = context is null ? null : context->Fingerprints.Next; one is not null; one = one->Next)
            {
                known.Add(new OtrFingerprint(Hex(one->Bytes), one->IsTrusted));
            }

            return known.ToImmutable();
        }
    }

    public LibOtr.MessageState StateOf(string name)
    {
        lock (_lock)
        {
            var context = Best(name);
            return context is null ? LibOtr.MessageState.Plain : context->State;
        }
    }

    /// <summary>The key that someone uses in the conversation now, or null when there is none.</summary>
    public OtrFingerprint? Current(string name)
    {
        lock (_lock)
        {
            var context = Best(name);
            return context is null || context->State == LibOtr.MessageState.Plain || context->Active is null ? null
                : new OtrFingerprint(Hex(context->Active->Bytes), context->Active->IsTrusted);
        }
    }

    public bool SetVerified(string name, bool isVerified)
    {
        lock (_lock)
        {
            var context = Best(name);
            if (context is null || context->State == LibOtr.MessageState.Plain || context->Active is null)
            {
                return false;
            }

            LibOtr.SetTrust(context->Active, isVerified ? "verified" : "");
            return true;
        }
    }

    /// <summary>
    /// Takes in a line of OTR. Text is what someone said, or null when the line was only for the
    /// programs. The lines are to be sent to them. libotr says little or nothing about something said
    /// in a conversation that it doesn't have, so the caller tells when a line is, or is a piece of,
    /// something that was said (<paramref name="isSaid"/>), and gets that as news.
    /// </summary>
    public (string? Text, ImmutableArray<string> Lines, ImmutableArray<OtrHappened> News) Receive(string name, string line, bool isSaid = false)
    {
        lock (_lock)
        {
            var isInternal = LibOtr.Receiving(State, _callbacks, Self, Account, Protocol, name, line, out var received, out var tlvs, out var context, 0, 0) != 0;
            var text = isInternal ? null : received is null ? line : Text(received);
            LibOtr.FreeMessage(received);
            if (tlvs != 0)
            {
                if (LibOtr.FindTlv(tlvs, LibOtr.Disconnected) != 0)
                {
                    _askers.Remove(name);
                    _news.Add(new OtrHappened(OtrNews.EndedByThem));
                }

                LibOtr.FreeTlvs(tlvs);
            }

            if (isSaid && string.IsNullOrEmpty(text) && !_news.Exists(n => n.News == OtrNews.EndedByThem)
                && (context is null ? Best(name) : context) is var its && (its is null || its->State != LibOtr.MessageState.Encrypted))
            {
                _news.RemoveAll(n => n.News == OtrNews.Unreadable);
                _news.Add(new OtrHappened(OtrNews.Missed));
            }

            var (lines, news) = Take(name, context);

            // One that only keeps the keys fresh has nothing in it.
            return (string.IsNullOrEmpty(text) ? null : text, lines, news);
        }
    }

    /// <summary>Encrypts something. No lines means that it couldn't be, and mustn't be sent.</summary>
    public ImmutableArray<string> Encrypt(string name, string text)
    {
        lock (_lock)
        {
            if (StateOf(name) != LibOtr.MessageState.Encrypted)
            {
                return [];
            }

            var error = LibOtr.Sending(State, _callbacks, Self, Account, Protocol, name, LibOtr.BestInstance, text, 0, out var sent,
                LibOtr.SendAllFragments, out _, 0, 0);
            LibOtr.FreeMessage(sent);
            var lines = Take(name).Lines;
            return error != 0 || lines.Any(l => !l.StartsWith("?OTR", StringComparison.Ordinal)) ? [] : lines;
        }
    }

    /// <summary>Ends the conversation, which tells the other side when it was encrypted.</summary>
    public ImmutableArray<string> End(string name)
    {
        lock (_lock)
        {
            _askers.Remove(name);
            var context = Best(name);
            var version = context is null ? 0 : context->Version;
            LibOtr.Disconnect(State, _callbacks, Self, Account, Protocol, name);
            if (context is null)
            {
                return Take(name).Lines;
            }

            // It has forgotten which version they talked in, which splitting the last line depends on.
            var now = context->Version;
            context->Version = version;
            var lines = Take(name, context).Lines;
            context->Version = now;
            return lines;
        }
    }

    /// <summary>
    /// Asks someone to prove that they know a secret, or answers when they asked us. Null when
    /// there is no encrypted conversation.
    /// </summary>
    public (bool IsAnswer, ImmutableArray<string> Lines)? Verify(string name, string? question, string secret)
    {
        lock (_lock)
        {
            var bytes = Encoding.UTF8.GetBytes(secret);
            if (question is null && _askers.Remove(name, out var instance))
            {
                var asker = LibOtr.FindContext(State, name, Account, Protocol, instance, 0, out _, 0, 0);
                if (asker is not null && asker->State == LibOtr.MessageState.Encrypted)
                {
                    LibOtr.Answer(State, _callbacks, Self, asker, bytes, (nuint)bytes.Length);
                    return (true, Take(name).Lines);
                }
            }

            var context = Best(name);
            if (context is null || context->State != LibOtr.MessageState.Encrypted)
            {
                return null;
            }

            _askers.Remove(name);
            if (question is null)
            {
                LibOtr.Verify(State, _callbacks, Self, context, bytes, (nuint)bytes.Length);
            }
            else
            {
                LibOtr.VerifyWithQuestion(State, _callbacks, Self, context, question, bytes, (nuint)bytes.Length);
            }

            return (false, Take(name).Lines);
        }
    }

    /// <summary>They asked us, and wait for an answer.</summary>
    public bool IsAsked(string name)
    {
        lock (_lock)
        {
            return _askers.ContainsKey(name);
        }
    }

    public ImmutableArray<string> StopVerifying(string name)
    {
        lock (_lock)
        {
            _askers.Remove(name);
            var context = Best(name);
            if (context is not null && context->State == LibOtr.MessageState.Encrypted)
            {
                LibOtr.StopVerifying(State, _callbacks, Self, context);
            }

            return Take(name).Lines;
        }
    }

    public void Poll()
    {
        lock (_lock)
        {
            LibOtr.Poll(State, _callbacks, Self);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            Free();
        }

        GC.SuppressFinalize(this);
    }

    private nint Self => GCHandle.ToIntPtr(_self);

    private LibOtr.Context* Best(string name) => LibOtr.FindContext(State, name, Account, Protocol, LibOtr.BestInstance, 0, out _, 0, 0);

    private (ImmutableArray<string> Lines, ImmutableArray<OtrHappened> News) Take(string name, LibOtr.Context* with = null)
    {
        // Something went wrong between the programs, so the other side has to know that it is over.
        if (_isBroken)
        {
            _isBroken = false;
            var context = Best(name);
            if (context is not null)
            {
                LibOtr.StopVerifying(State, _callbacks, Self, context);
            }
        }

        // A success that they asked for proves who we are to them, and nothing to us.
        for (var i = 0; i < _news.Count; i++)
        {
            if (_news[i].News == OtrNews.Verified && Current(name) is not { IsVerified: true })
            {
                _news[i] = new OtrHappened(OtrNews.AnsweredThem);
            }
        }

        var taken = (Lines: Lines(name, with), News: _news.ToImmutableArray());
        _lines.Clear();
        _news.Clear();
        return taken;
    }

    private ImmutableArray<string> Lines(string name, LibOtr.Context* context)
    {
        var lines = ImmutableArray.CreateBuilder<string>();
        foreach (var line in _lines)
        {
            lines.AddRange(Split(name, line, context));
        }

        return lines.ToImmutable();
    }

    // libotr splits what is long, except for a few lines, such as the one that ends a conversation.
    private ImmutableArray<string> Split(string name, string line, LibOtr.Context* context)
    {
        var longest = _longest(name);
        context = context is null ? Best(name) : context;
        if (line.Length <= longest || context is null || context->Version < 2 || !line.StartsWith("?OTR:", StringComparison.Ordinal))
        {
            return [line];
        }

        var count = ((line.Length - 1) / (longest - (context->Version == 3 ? 37 : 19))) + 1;
        if (LibOtr.Split(longest, count, out var fragments, context, line) != 0)
        {
            return [line];
        }

        var lines = ImmutableArray.CreateBuilder<string>(count);
        for (var i = 0; i < count; i++)
        {
            lines.Add(Text(fragments[i]));
        }

        LibOtr.FreeFragments(ref fragments, (ushort)count);
        return lines.MoveToImmutable();
    }

    private bool _isBroken;

    private void Free()
    {
        if (_state != 0)
        {
            LibOtr.FreeUserState(_state);
            _state = 0;
            NativeMemory.Free(_callbacks);
            _self.Free();
        }
    }

    private static string Text(byte* text) => Marshal.PtrToStringUTF8((nint)text) ?? "";

    // As OTR programs show them, in five groups of eight.
    private static string Hex(byte* hash) =>
        string.Join(' ', Convert.ToHexString(new ReadOnlySpan<byte>(hash, FingerprintLength)).Chunk(8).Select(c => new string(c)));

    private static byte* Fixed(string text) => (byte*)Marshal.StringToCoTaskMemUTF8(text);

    // ---- What libotr calls. It does so only while we call it, and nothing may be thrown at it.

    private static bool TryGet(nint data, [NotNullWhen(true)] out OtrEngine? engine)
    {
        engine = GCHandle.FromIntPtr(data).Target as OtrEngine;
        return engine is not null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint Policy(nint data, LibOtr.Context* context) => LibOtr.PolicyManual;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CreateKey(nint data, byte* account, byte* protocol)
    {
        // It is there from the start.
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int IsLoggedIn(nint data, byte* account, byte* protocol, byte* name) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Inject(nint data, byte* account, byte* protocol, byte* name, byte* line)
    {
        if (TryGet(data, out var engine))
        {
            engine._lines.Add(Text(line));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void NewFingerprint(nint data, nint state, byte* account, byte* protocol, byte* name, byte* fingerprint)
    {
        if (TryGet(data, out var engine))
        {
            engine._news.Add(new OtrHappened(OtrNews.NewFingerprint));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WriteFingerprints(nint data)
    {
        // They are saved after every line that could have changed them.
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void GoneSecure(nint data, LibOtr.Context* context)
    {
        if (TryGet(data, out var engine))
        {
            engine._news.Add(new OtrHappened(OtrNews.Started));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StillSecure(nint data, LibOtr.Context* context, int isReply)
    {
        if (TryGet(data, out var engine))
        {
            engine._news.Add(new OtrHappened(OtrNews.Started));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int LongestMessage(nint data, LibOtr.Context* context)
    {
        try
        {
            return TryGet(data, out var engine) ? engine._longest(Text(context->Name)) : 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* ErrorText(nint data, LibOtr.Context* context, LibOtr.ErrorCode code) => code switch
    {
        LibOtr.ErrorCode.Encryption => CantEncrypt,
        LibOtr.ErrorCode.NotInPrivate => NotPrivate,
        LibOtr.ErrorCode.Unreadable => CantRead,
        LibOtr.ErrorCode.Malformed => Malformed,
        _ => null,
    };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void FreeErrorText(nint data, byte* text)
    {
        // They are always the same ones.
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Smp(nint data, LibOtr.SmpEvent happened, LibOtr.Context* context, ushort percent, byte* question)
    {
        if (!TryGet(data, out var engine))
        {
            return;
        }

        if (happened is LibOtr.SmpEvent.AskedForAnswer or LibOtr.SmpEvent.AskedForSecret)
        {
            engine._askers[Text(context->Name)] = context->TheirInstance;
        }
        else if (happened != LibOtr.SmpEvent.InProgress)
        {
            engine._askers.Remove(Text(context->Name));
        }

        engine._isBroken |= happened is LibOtr.SmpEvent.Cheated or LibOtr.SmpEvent.Error;
        OtrNews? news = happened switch
        {
            LibOtr.SmpEvent.AskedForAnswer => OtrNews.AskedForAnswer,
            LibOtr.SmpEvent.AskedForSecret => OtrNews.AskedForSecret,
            LibOtr.SmpEvent.Success => OtrNews.Verified,
            LibOtr.SmpEvent.Failure => OtrNews.NotVerified,
            LibOtr.SmpEvent.Aborted or LibOtr.SmpEvent.Cheated or LibOtr.SmpEvent.Error => OtrNews.VerifyingStopped,
            _ => null,
        };
        if (news is { } what)
        {
            engine._news.Add(new OtrHappened(what, question is null ? "" : Text(question)));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Message(nint data, LibOtr.MessageEvent happened, LibOtr.Context* context, byte* message, uint error)
    {
        if (!TryGet(data, out var engine))
        {
            return;
        }

        OtrNews? news = happened switch
        {
            LibOtr.MessageEvent.Resent => OtrNews.Resent,
            LibOtr.MessageEvent.NotInPrivate or LibOtr.MessageEvent.Unreadable or LibOtr.MessageEvent.Malformed
                or LibOtr.MessageEvent.Unrecognized => OtrNews.Unreadable,
            LibOtr.MessageEvent.SetupError or LibOtr.MessageEvent.GeneralError => OtrNews.Error,
            LibOtr.MessageEvent.Unencrypted => OtrNews.NotEncrypted,
            _ => null,
        };
        if (news is { } what)
        {
            engine._news.Add(new OtrHappened(what, message is null ? "" : Text(message)));
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CreateInstance(nint data, byte* account, byte* protocol)
    {
        // It is there from the start.
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SetTimer(nint data, uint seconds)
    {
        if (TryGet(data, out var engine))
        {
            engine.PollEvery = seconds == 0 ? null : TimeSpan.FromSeconds(seconds);
        }
    }
}
