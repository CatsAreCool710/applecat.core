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
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>A file from somebody else only leads to files on this computer. No path of these tests names another one.</summary>
public sealed class LocalFilesTests
{
    [Theory]
    [InlineData(@"\??\UNC\127.0.0.1\share\x")]
    [InlineData(@"\\?\UNC\127.0.0.1\share\x")]
    [InlineData(@"\\.\UNC\127.0.0.1\share\x")]
    [InlineData(@"\\.\C:\x")]
    [InlineData(@"\\?\C:\x")]
    [InlineData(@"\??\C:\x")]
    [InlineData("//127.0.0.1/x")]
    [InlineData(@"/\127.0.0.1/x")]
    [InlineData("/??/UNC/127.0.0.1/x")]
    [InlineData(@"\GLOBAL??\UNC\127.0.0.1\x")]
    [InlineData(@"\x")]
    [InlineData("C:x")]
    [InlineData("C:")]
    [InlineData("x")]
    [InlineData("")]
    [InlineData("file://127.0.0.1/x")]
    [InlineData(" //127.0.0.1/x")]
    [InlineData("ＣＣ:\\x")]
    public void Only_a_path_on_a_drive_is_here(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has these paths");
        Assert.False(LocalFiles.IsHere(path));
    }

    [Fact]
    public void A_file_of_this_computer_is_here()
    {
        var file = Path.Combine(Path.GetTempPath(), "ann.pem");
        Assert.True(LocalFiles.IsHere(file));
        Assert.True(LocalFiles.IsHere(file.Replace('\\', '/')));
    }

    [Fact]
    public void A_certificate_by_another_way_to_write_a_path_is_not_opened() => OneThread.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has these paths");
        var folder = Directory.CreateTempSubdirectory("applecat-local-").FullName;
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var made = new CertificateRequest("CN=ann", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(9));
            var file = Path.Combine(folder, "ann.pem");
            await File.WriteAllTextAsync(file, made.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem());

            // It is a real one, so whether it was opened shows.
            foreach (var (path, isTaken) in new[] { (file, true), (@"\??\" + file, false), (@"\\.\" + file, false), (@"\\?\" + file, false) })
            {
                await using var t = new TestApp(settings: new Settings());
                var its = Assert.Single(Importing.Read($$"""servers = ( { address = "irc.example.org"; chatnet = "Net"; use_tls = "yes"; tls_cert = "{{path.Replace("\\", "\\\\", StringComparison.Ordinal)}}"; } );"""));
                var result = Importing.AddAll(t.App, [its], ImportConnect.None);
                Assert.Equal(isTaken, result.Networks[0].Config.CertificateFile.Length > 0);
                Assert.Equal(!isTaken, result.Text.Contains("The certificate couldn't be read", StringComparison.Ordinal));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });
}
