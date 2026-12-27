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

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AppleCat.Core.Tests;

/// <summary>
/// A real Ergo server that only this computer can reach. Used when APPLECAT_ERGO holds the path
/// of its program; without it these tests are skipped.
/// </summary>
public sealed class ErgoServer : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-ergo-").FullName;
    private Process? _process;

    public static string Program { get; } = Environment.GetEnvironmentVariable("APPLECAT_ERGO") ?? "";

    public static bool IsHere => File.Exists(Program);

    public int Port { get; } = FreePort();

    public int SecurePort { get; } = FreePort();

    public string Fingerprint { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        if (!IsHere)
        {
            return;
        }

        var home = Path.GetDirectoryName(Path.GetFullPath(Program))!;
        var config = await File.ReadAllTextAsync(Path.Combine(home, "default.yaml"));
        foreach (var (from, to) in new[]
        {
            ("\"127.0.0.1:6667\":", $"\"127.0.0.1:{Port}\":"),
            ("\"[::1]:6667\":", "#"),
            ("\":6697\":", $"\"127.0.0.1:{SecurePort}\":"),
            ("path: languages", "path: '" + Path.Combine(home, "languages") + "'"),
            ("motd: ergo.motd", "motd: '" + Path.Combine(home, "ergo.motd") + "'"),
            ("allow-individual-delete: false", "allow-individual-delete: true"),
        })
        {
            Assert.Contains(from, config, StringComparison.Ordinal);
            config = config.Replace(from, to, StringComparison.Ordinal);
        }

        await File.WriteAllTextAsync(Path.Combine(_folder, "ircd.yaml"), config);
        foreach (var step in new[] { "mkcerts", "initdb" })
        {
            using var process = Run(step);
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }

        using (var certificate = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(_folder, "fullchain.pem"))))
        {
            Fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        }

        await StartAsync();
    }

    public async Task StartAsync()
    {
        _process = Run("run");
        for (var i = 0; ; i++)
        {
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, Port);
                return;
            }
            catch (SocketException) when (i < 100 && !_process.HasExited)
            {
                await Task.Delay(100);
            }
        }
    }

    public async Task StopAsync()
    {
        if (_process is { } process)
        {
            _process = null;
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            process.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private Process Run(string command)
    {
        var start = new ProcessStartInfo(Program, [command, "--conf", "ircd.yaml", "--quiet"])
        {
            WorkingDirectory = _folder,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        var process = Process.Start(start)!;
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
