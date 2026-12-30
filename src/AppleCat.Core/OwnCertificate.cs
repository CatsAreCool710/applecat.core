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

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AppleCat.Core;

/// <summary>A certificate of the user's own, to log in with instead of a password.</summary>
public static class OwnCertificate
{
    /// <summary>
    /// Makes a certificate in a file that needs the password. Its key is of the kind that a login
    /// by key takes too. The name is all that others see in it.
    /// </summary>
    public static void Make(string file, string password, string name, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(name);
        var request = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], critical: false));
        using var made = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        // Never over another one, which an account may depend on.
        using var stream = PrivateFile.Create(file, replaces: false);
        stream.Write(made.Export(X509ContentType.Pkcs12, password));
    }

    /// <summary>The settings can go to another system, so the path has the sign there that all of them take.</summary>
    internal static string PathFor(string saved) =>
        saved.StartsWith(Backup.Certificates + "\\", StringComparison.OrdinalIgnoreCase) ? saved.Replace('\\', '/') : saved;

    /// <summary>Makes one for a network, in the program's own folder. Gives the file, which is relative to that, and its password.</summary>
    public static (string File, string Password) MakeFor(ChatApp app, NetworkConfig config)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(config);
        var file = $"{Backup.Certificates}/{config.Id}-{app.Clock.GetUtcNow().ToUnixTimeSeconds()}.pfx";
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Make(Path.Combine(app.DataFolder, file), password, "AppleCat", app.Clock.GetUtcNow());
        return (file, password);
    }

    /// <summary>
    /// Copies a certificate from elsewhere into the program's own folder, with a password of its own.
    /// Its key can be in a file of its own. Throws when they can't be read or don't belong together.
    /// </summary>
    public static (string File, string Password) CopyFor(ChatApp app, NetworkConfig config, string from, string key, string password)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(key);
        var isPem = !Path.GetExtension(from).ToUpperInvariant().Equals(".PFX", StringComparison.Ordinal) && !Path.GetExtension(from).ToUpperInvariant().Equals(".P12", StringComparison.Ordinal);
        using var its = !isPem ? X509CertificateLoader.LoadPkcs12FromFile(from, password, X509KeyStorageFlags.Exportable)
            : string.IsNullOrEmpty(password) ? X509Certificate2.CreateFromPemFile(from, key.Length > 0 ? key : null)
            : X509Certificate2.CreateFromEncryptedPemFile(from, password, key.Length > 0 ? key : null);
        if (!its.HasPrivateKey)
        {
            throw new CryptographicException("The certificate has no key");
        }

        var file = $"{Backup.Certificates}/{config.Id}-{app.Clock.GetUtcNow().ToUnixTimeSeconds()}.pfx";
        var made = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var full = Path.Combine(app.DataFolder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var stream = PrivateFile.Create(full, replaces: false);
        stream.Write(its.Export(X509ContentType.Pkcs12, made));
        return (file, made);
    }

    /// <summary>Opens a PFX or PEM file.</summary>
    public static X509Certificate2 Load(string file, string? password)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!file.EndsWith(".pem", StringComparison.OrdinalIgnoreCase))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(file, password);
        }

        using var pem = string.IsNullOrEmpty(password)
            ? X509Certificate2.CreateFromPemFile(file)
            : X509Certificate2.CreateFromEncryptedPemFile(file, password);

        // Windows can only use the key for a connection after this.
        return X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>The key for logins by key, which take only one kind.</summary>
    internal static ECDsa KeyOf(X509Certificate2 certificate) => certificate.GetECDsaPrivateKey() is { KeySize: 256 } key ? key
        : throw new CryptographicException("This certificate can't be used to log in by key, which needs an ECDSA key of the kind P-256");

    /// <summary>What an account has to know for logins by key, as NickServ takes it.</summary>
    public static string? PublicKeyOf(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        using var key = certificate.GetECDsaPublicKey();
        if (key is not { KeySize: 256 })
        {
            return null;
        }

        var point = key.ExportParameters(includePrivateParameters: false).Q;
        return Convert.ToBase64String([(byte)(2 + (point.Y![^1] & 1)), .. point.X!]);
    }

    /// <summary>What to say to someone whose text isn't one.</summary>
    public const string NoFingerprint = "That isn't a certificate's fingerprint. It has 64 or 128 digits and letters from A to F";

    /// <summary>A SHA-256 or SHA-512 fingerprint without its colons, or null when it is neither.</summary>
    public static string? ReadFingerprint(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var digits = text.Replace(":", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        return digits.Length is 64 or 128 && digits.All(char.IsAsciiHexDigit) ? digits : null;
    }

    /// <summary>Several, with spaces or commas between them. Null when one of them is wrong.</summary>
    public static List<string>? ReadFingerprints(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var all = text.Split([' ', ',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(ReadFingerprint).ToList();
        return all.Contains(null) ? null : [.. all.OfType<string>().Distinct()];
    }

    /// <summary>What accounts know it by. Networks differ in which of the two they take.</summary>
    public static (string Sha256, string Sha512) FingerprintsOf(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return (Convert.ToHexStringLower(SHA256.HashData(certificate.RawDataMemory.Span)), Convert.ToHexStringLower(SHA512.HashData(certificate.RawDataMemory.Span)));
    }
}
