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

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AppleCat.Core;

/// <summary>
/// The parts of libotr that <see cref="OtrEngine"/> calls, as its headers have them, and of
/// libgcrypt, which it is built on. On Windows both are beside the program. Elsewhere they are the
/// system's own.
/// </summary>
internal static unsafe partial class LibOtr
{
    private const string Otr = "libotr";
    private const string Gcrypt = "libgcrypt";

    /// <summary>The instance of the other side's programs that is safest to talk to, and heard last.</summary>
    public const uint BestInstance = 1;

    /// <summary>Answers and offers versions 2 and 3, and does nothing that wasn't asked for.</summary>
    public const uint PolicyManual = 0x02 | 0x04;

    public const int SendAllFragments = 1;
    public const ushort Disconnected = 1;

    private static readonly Lazy<bool> Ready = new(Prepare);

    public enum MessageState
    {
        Plain,
        Encrypted,
        Finished,
    }

    public enum MessageType
    {
        NotOtr,
        TaggedPlain,
        Query,
        DhCommit,
        DhKey,
        RevealSignature,
        Signature,
        OldKeyExchange,
        Data,
        Error,
        Unknown,
    }

    public enum ErrorCode
    {
        None,
        Encryption,
        NotInPrivate,
        Unreadable,
        Malformed,
    }

    public enum SmpEvent
    {
        None,
        Error,
        Aborted,
        Cheated,
        AskedForAnswer,
        AskedForSecret,
        InProgress,
        Success,
        Failure,
    }

    public enum MessageEvent
    {
        None,
        EncryptionRequired,
        EncryptionError,
        ConnectionEnded,
        SetupError,
        Reflected,
        Resent,
        NotInPrivate,
        Unreadable,
        Malformed,
        HeartbeatReceived,
        HeartbeatSent,
        GeneralError,
        Unencrypted,
        Unrecognized,
        ForOtherInstance,
    }

    /// <summary>libotr is there and works.</summary>
    public static bool IsAvailable => Ready.Value;

    private static bool Prepare()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(typeof(LibOtr).Assembly, (name, _, _) => name switch
            {
                Otr => Load("libotr-5.dll", "libotr.5.dylib", "libotr.so.5"),
                Gcrypt => Load("libgcrypt-20.dll", "libgcrypt.20.dylib", "libgcrypt.so.20"),
                _ => 0,
            });
            return Init(4, 1, 1) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return false;
        }
    }

    // Windows: only the ones that came with the program, as a folder on the path could have anything
    // in it. Mac: those beside the program first, then where Homebrew and MacPorts put them.
    private static nint Load(string windows, string mac, string other)
    {
        string[] places = OperatingSystem.IsWindows() ? [Path.Combine(AppContext.BaseDirectory, windows)]
            : OperatingSystem.IsMacOS() ? [Path.Combine(AppContext.BaseDirectory, mac), "/opt/homebrew/lib/" + mac, "/usr/local/lib/" + mac, "/opt/local/lib/" + mac, mac]
            : [other];
        return places.Select(p => NativeLibrary.TryLoad(p, out var library) ? library : 0).FirstOrDefault(l => l != 0);
    }

    [LibraryImport(Otr, EntryPoint = "otrl_init")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint Init(uint major, uint minor, uint sub);

    [LibraryImport(Otr, EntryPoint = "otrl_userstate_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint CreateUserState();

    [LibraryImport(Otr, EntryPoint = "otrl_userstate_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void FreeUserState(nint state);

    [LibraryImport(Otr, EntryPoint = "otrl_message_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void FreeMessage(byte* message);

    [LibraryImport(Otr, EntryPoint = "otrl_message_sending", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint Sending(nint state, Callbacks* callbacks, nint data, string account, string protocol, string recipient,
        uint instance, string message, nint tlvs, out byte* sent, int fragments, out Context* context, nint add, nint addData);

    [LibraryImport(Otr, EntryPoint = "otrl_message_receiving", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int Receiving(nint state, Callbacks* callbacks, nint data, string account, string protocol, string sender,
        string message, out byte* received, out nint tlvs, out Context* context, nint add, nint addData);

    [LibraryImport(Otr, EntryPoint = "otrl_message_disconnect_all_instances", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Disconnect(nint state, Callbacks* callbacks, nint data, string account, string protocol, string name);

    [LibraryImport(Otr, EntryPoint = "otrl_message_initiate_smp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Verify(nint state, Callbacks* callbacks, nint data, Context* context, byte[] secret, nuint length);

    [LibraryImport(Otr, EntryPoint = "otrl_message_initiate_smp_q", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void VerifyWithQuestion(nint state, Callbacks* callbacks, nint data, Context* context, string question, byte[] secret, nuint length);

    [LibraryImport(Otr, EntryPoint = "otrl_message_respond_smp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Answer(nint state, Callbacks* callbacks, nint data, Context* context, byte[] secret, nuint length);

    [LibraryImport(Otr, EntryPoint = "otrl_message_abort_smp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void StopVerifying(nint state, Callbacks* callbacks, nint data, Context* context);

    [LibraryImport(Otr, EntryPoint = "otrl_message_poll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Poll(nint state, Callbacks* callbacks, nint data);

    [LibraryImport(Otr, EntryPoint = "otrl_proto_message_type", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial MessageType TypeOf(string message);

    [LibraryImport(Otr, EntryPoint = "otrl_proto_fragment_create", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint Split(int longest, int count, out byte** fragments, Context* context, string message);

    [LibraryImport(Otr, EntryPoint = "otrl_proto_fragment_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void FreeFragments(ref byte** fragments, ushort count);

    [LibraryImport(Otr, EntryPoint = "otrl_tlv_find")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint FindTlv(nint tlvs, ushort type);

    [LibraryImport(Otr, EntryPoint = "otrl_tlv_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void FreeTlvs(nint tlvs);

    [LibraryImport(Otr, EntryPoint = "otrl_context_find", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial Context* FindContext(nint state, string name, string account, string protocol, uint instance, int adds,
        out int isAdded, nint add, nint addData);

    [LibraryImport(Otr, EntryPoint = "otrl_context_find_fingerprint")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial Fingerprint* FindFingerprint(Context* context, byte[] fingerprint, int adds, out int isAdded);

    [LibraryImport(Otr, EntryPoint = "otrl_context_set_trust", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void SetTrust(Fingerprint* fingerprint, string trust);

    [LibraryImport(Otr, EntryPoint = "otrl_privkey_fingerprint_raw", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial byte* OwnFingerprint(nint state, byte* fingerprint, string account, string protocol);

    [LibraryImport(Otr, EntryPoint = "otrl_privkey_read_FILEp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint ReadKeys(nint state, nint file);

    [LibraryImport(Otr, EntryPoint = "otrl_instag_read_FILEp")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint ReadInstances(nint state, nint file);

    [LibraryImport(Otr, EntryPoint = "otrl_privkey_read", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint ReadKeysOf(nint state, string file);

    [LibraryImport(Otr, EntryPoint = "otrl_instag_read", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint ReadInstancesOf(nint state, string file);

    [LibraryImport(Otr, EntryPoint = "otrl_instag_get_new")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint NewInstance();

    // ---- Making a key. libotr itself only makes one together with a file of it.

    [LibraryImport(Gcrypt, EntryPoint = "gcry_sexp_new", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint NewExpression(out nint expression, string text, nuint length, int detects);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_sexp_new")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint ReadExpression(out nint expression, byte[] text, nuint length, int detects);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_pk_testkey")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint TestKey(nint key);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_pk_genkey")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint GenerateKey(out nint key, nint parameters);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_sexp_find_token", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nint FindToken(nint expression, string token, nuint length);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_sexp_sprint")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nuint Print(nint expression, int mode, byte* buffer, nuint length);

    [LibraryImport(Gcrypt, EntryPoint = "gcry_sexp_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void Release(nint expression);

    /// <summary>
    /// Makes a private key of the only kind that OTR has, 1024-bit DSA, as the text that libotr
    /// keeps in its files. Takes up to a few seconds, and can be done on any thread.
    /// One number in 200 is written as letters with accents and the like in place of digits, and a single wrong one makes the key
    /// useless. So each byte is a character here, and nothing else.
    /// </summary>
    public static string MakeKey(string account, string protocol)
    {
        const int Advanced = 3;
        if (!IsAvailable)
        {
            throw new InvalidOperationException("libotr isn't there.");
        }

        nint parameters = 0, both = 0, key = 0;
        try
        {
            if (NewExpression(out parameters, "(genkey (dsa (nbits 4:1024)))", 0, 1) != 0 || GenerateKey(out both, parameters) != 0
                || (key = FindToken(both, "private-key", 0)) == 0)
            {
                throw new InvalidOperationException("The key couldn't be made.");
            }

            var text = new byte[(int)Print(key, Advanced, null, 0)];
            fixed (byte* start = text)
            {
                var length = (int)Print(key, Advanced, start, (nuint)text.Length);
                return $"(privkeys\n (account\n(name {account})\n(protocol {protocol})\n{Encoding.Latin1.GetString(text, 0, length)}\n )\n)\n";
            }
        }
        finally
        {
            Release(key);
            Release(both);
            Release(parameters);
        }
    }

    /// <summary>
    /// Whether what is in a key goes together. Without that, all looks well, but nobody can talk with whoever has it. Until
    /// December 2026 some keys were saved wrongly.
    /// </summary>
    public static bool IsWhole(string key)
    {
        nint all = 0, own = 0;
        try
        {
            var bytes = Encoding.Latin1.GetBytes(key);
            return ReadExpression(out all, bytes, (nuint)bytes.Length, 1) == 0 && (own = FindToken(all, "private-key", 0)) != 0 && TestKey(own) == 0;
        }
        finally
        {
            Release(own);
            Release(all);
        }
    }

    /// <summary>Gives libotr a private key, without it ever being in a file where Windows allows that.</summary>
    public static bool UseKey(nint state, string key) => Read(key, file => ReadKeys(state, file), path => ReadKeysOf(state, path));

    /// <summary>Tells libotr which number this program has among those of the same account.</summary>
    public static bool UseInstance(nint state, string account, string protocol, uint instance) =>
        Read($"{account}\t{protocol}\t{instance:x8}\n", file => ReadInstances(state, file), path => ReadInstancesOf(state, path));

    // It reads only what C calls a file. On Windows one end of a pipe is one too.
    private static bool Read(string text, Func<nint, uint> read, Func<string, uint> readPath)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        if (OperatingSystem.IsWindows())
        {
            using var writer = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out, HandleInheritability.None, 1 << 16);
            var descriptor = OpenHandle(writer.ClientSafePipeHandle.DangerousGetHandle(), 0);
            var file = descriptor < 0 ? 0 : OpenDescriptor(descriptor, "rb");
            if (file == 0)
            {
                return false;
            }

            // C closes it now, with the file.
            writer.ClientSafePipeHandle.SetHandleAsInvalid();
            writer.Write(bytes);
            writer.Dispose();
            try
            {
                return read(file) == 0;
            }
            finally
            {
                _ = CloseFile(file);
            }
        }

        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            }))
            {
                stream.Write(bytes);
            }

            return readPath(path) == 0;
        }
        finally
        {
            File.Delete(path);
        }
    }

    [LibraryImport("ucrtbase", EntryPoint = "_open_osfhandle")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int OpenHandle(nint handle, int flags);

    [LibraryImport("ucrtbase", EntryPoint = "_fdopen", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenDescriptor(int descriptor, string mode);

    [LibraryImport("ucrtbase", EntryPoint = "fclose")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CloseFile(nint file);

    // ---- What it calls, and what it keeps. The order is that of the headers.

    /// <summary>OtrlMessageAppOps. What is left out is null, which libotr takes for not wanted.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Callbacks
    {
        public delegate* unmanaged[Cdecl]<nint, Context*, uint> Policy;
        public delegate* unmanaged[Cdecl]<nint, byte*, byte*, void> CreateKey;
        public delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, int> IsLoggedIn;
        public delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, byte*, void> Inject;
        public nint UpdateContexts;
        public delegate* unmanaged[Cdecl]<nint, nint, byte*, byte*, byte*, byte*, void> NewFingerprint;
        public delegate* unmanaged[Cdecl]<nint, void> WriteFingerprints;
        public delegate* unmanaged[Cdecl]<nint, Context*, void> GoneSecure;
        public nint GoneInsecure;
        public delegate* unmanaged[Cdecl]<nint, Context*, int, void> StillSecure;
        public delegate* unmanaged[Cdecl]<nint, Context*, int> LongestMessage;
        public nint AccountName;
        public nint FreeAccountName;
        public nint ReceivedKey;
        public delegate* unmanaged[Cdecl]<nint, Context*, ErrorCode, byte*> ErrorText;
        public delegate* unmanaged[Cdecl]<nint, byte*, void> FreeErrorText;
        public nint ResentPrefix;
        public nint FreeResentPrefix;
        public delegate* unmanaged[Cdecl]<nint, SmpEvent, Context*, ushort, byte*, void> Smp;
        public delegate* unmanaged[Cdecl]<nint, MessageEvent, Context*, byte*, uint, void> Message;
        public delegate* unmanaged[Cdecl]<nint, byte*, byte*, void> CreateInstance;
        public nint Convert;
        public nint FreeConverted;
        public delegate* unmanaged[Cdecl]<nint, uint, void> SetTimer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Fingerprint
    {
        public Fingerprint* Next;
        public nint ToUs;
        public byte* Bytes;
        public Context* Context;
        public byte* Trust;

        public readonly bool IsTrusted => Trust is not null && *Trust != 0;
    }

    /// <summary>ConnContext: one program of one person that we talk with.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Context
    {
        public Context* Next;
        public nint ToUs;
        public nint Private;
        public byte* Name;
        public byte* Account;
        public byte* Protocol;
        public Context* Master;
        public Context* LastReceived;
        public Context* LastSent;
        public Context* Last;
        public uint OurInstance;
        public uint TheirInstance;
        public MessageState State;
        public Authentication Authentication;

        /// <summary>The known fingerprints follow this one, which is empty. Only a master context has them.</summary>
        public Fingerprint Fingerprints;
        public Fingerprint* Active;
        public fixed byte SessionId[20];
        public nuint SessionIdLength;
        public int SessionIdHalf;
        public uint Version;
        public int Offer;
        public nint AppData;
        public nint FreeAppData;
        public nint Smp;
    }

    /// <summary>OtrlAuthInfo, which only has to have the right size.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Authentication
    {
        public int State;
        public nint Context;
        public uint KeyGroup;
        public nint KeyPrivate;
        public nint KeyPublic;
        public uint OurKeyId;
        public nint EncryptedKey;
        public nuint EncryptedKeyLength;
        public fixed byte R[16];
        public fixed byte KeyHash[32];
        public nint TheirPublic;
        public uint TheirKeyId;
        public nint C;
        public nint C2;
        public nint M1;
        public nint M12;
        public nint M2;
        public nint M22;
        public fixed byte TheirFingerprint[20];
        public int IsInitiated;
        public uint Version;
        public fixed byte SecureId[20];
        public nuint SecureIdLength;
        public int SecureIdHalf;
        public nint LastMessage;
        public long CommitSentAt;
    }
}
