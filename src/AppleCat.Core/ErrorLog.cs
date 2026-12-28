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

namespace AppleCat.Core;

/// <summary>Writes down what goes wrong in AppleCat itself. Never what people say.</summary>
public static class ErrorLog
{
    private static readonly Lock Lock = new();

    public static string? Path { get; set; }

    public static void Write(Exception e)
    {
        ArgumentNullException.ThrowIfNull(e);
        Write(e.ToString());
    }

    /// <summary>The end of what was written down, from the start of an entry.</summary>
    internal static string Latest(int most)
    {
        lock (Lock)
        {
            try
            {
                var text = Path is not null && File.Exists(Path) ? File.ReadAllText(Path) : "";
                if (text.Length <= most)
                {
                    return text;
                }

                var end = text[^most..];
                return end[(end.IndexOf('\n', StringComparison.Ordinal) + 1)..];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
        }
    }

    public static void Write(string text)
    {
        if (Path is null)
        {
            return;
        }

        lock (Lock)
        {
            try
            {
                if (File.Exists(Path) && new FileInfo(Path).Length > 1_000_000)
                {
                    File.Move(Path, Path + ".old", overwrite: true);
                }

                PrivateFile.Prepare(Path);
                File.AppendAllText(Path, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nowhere left to say so.
            }
        }
    }
}
