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
using AppleCat.Irc.Net;

namespace AppleCat.Core;

/// <summary>Writes every line to and from the servers to a file, without passwords, for finding out what goes wrong.</summary>
internal sealed class RawLog(ChatApp app) : IDisposable
{
    private StreamWriter? _file;

    public string? Path { get; private set; }

    /// <summary>Begins to write, at the end of a file that is there. Gives what is wrong, or null.</summary>
    public string? Open(string path)
    {
        Close();
        try
        {
            PrivateFile.Prepare(path);
            _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return e.Message;
        }

        Path = path;
        app.RawLine += Write;
        app.UpdateRawLines();
        return null;
    }

    public void Dispose() => Close();

    public void Close()
    {
        if (_file is null)
        {
            return;
        }

        app.RawLine -= Write;
        _file.Dispose();
        (_file, Path) = (null, null);
        app.UpdateRawLines();
    }

    private void Write(ChatNetwork network, RawLineEvent line)
    {
        try
        {
            _file?.WriteLine($"{app.Clock.GetUtcNow().ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {network.Title} {(line.IsFromServer ? "in" : "out")}: {line.Line}");
        }
        catch (IOException e)
        {
            Close();
            app.Announcer.Problem("The raw log can't be written: " + e.Message);
        }
    }
}
