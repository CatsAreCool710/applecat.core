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
                var text = Path is { } path && File.Exists(path) ? File.ReadAllText(path) : "";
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

    /// <summary>The settings file itself couldn't keep this for next time.</summary>
    internal static void Unsaved(string problem)
    {
        if (Path is not { } path)
        {
            return;
        }

        lock (Lock)
        {
            Write("Settings couldn't be saved: " + problem);
            try
            {
                PrivateFile.Create(path + ".unsaved").Dispose();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The folder with the log may be full too.
            }
        }
    }

    internal static bool TakeUnsaved()
    {
        lock (Lock)
        {
            if (Path is not { } path || !File.Exists(path + ".unsaved"))
            {
                return false;
            }

            try
            {
                File.Delete(path + ".unsaved");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Say it even if we can't take the mark away.
            }

            return true;
        }
    }

    public static void Write(string text)
    {
        // Taken once, as another thread can change it meanwhile.
        if (Path is not { } path)
        {
            return;
        }

        lock (Lock)
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                {
                    File.Move(path, path + ".old", overwrite: true);
                }

                PrivateFile.Prepare(path);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {text}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Nowhere left to say so.
            }
        }
    }
}
