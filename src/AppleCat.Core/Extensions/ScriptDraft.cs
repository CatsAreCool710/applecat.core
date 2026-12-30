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
using System.Security.Cryptography;
using System.Text;

namespace AppleCat.Core.Extensions;

/// <summary>What was left in the script editor the last time.</summary>
public enum DraftState
{
    None,
    There,
    ScriptChanged,
    Unreadable,
}

/// <summary>What one editor keeps beside its script, together with the version it started from.</summary>
public sealed class ScriptDraft
{
    private readonly string _usual;
    private readonly string _original;
    private string _from;
    private string? _mark;
    private int _number;
    private (string FileName, string? Text, string? Mark)? _declined;

    public ScriptDraft(string path) : this(path, File.ReadAllText(path)) { }

    /// <summary>Use the same text that was read for the editor, before changing line endings.</summary>
    public ScriptDraft(string path, string script)
    {
        _usual = FileName = path + ".unsaved";
        _original = _from = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        try
        {
            // If the last editor couldn't read a draft it may have kept another one beside it.
            var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
            var prefix = Path.GetFileName(_usual) + ".";
            foreach (var other in Directory.EnumerateFiles(folder, prefix + "*"))
            {
                var file = Path.GetFileName(other);
                if (file.Length > prefix.Length && int.TryParse(file.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > _number)
                {
                    _number = number;
                    FileName = other;
                }
            }

            Text = File.ReadAllText(FileName);
            _mark = ReadMark();
            var changed = _mark is null ? File.GetLastWriteTimeUtc(path) > File.GetLastWriteTimeUtc(FileName) : _mark != _original;
            State = changed ? DraftState.ScriptChanged : DraftState.There;
            _from = _mark ?? (changed ? "unknown" : _original);
        }
        catch (FileNotFoundException) when (Text is null)
        {
            State = DraftState.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            State = DraftState.Unreadable;
            Problem = e.Message;
            Text = null;
        }
    }

    public DraftState State { get; private set; }

    public string Problem { get; private set; } = "";

    public string? Text { get; private set; }

    public string FileName { get; private set; }

    private string Next => $"{_usual}.{_number + 1}";

    private const string MarkEnd = ".from";

    private string Mark => FileName + MarkEnd;

    /// <summary>The user chose the script on disk. Leave the old draft for them and keep new changes separately.</summary>
    public void StartFromCurrent()
    {
        if (State is DraftState.There or DraftState.ScriptChanged)
        {
            _declined = (FileName, Text, _mark);
            Advance();
            Text = _mark = null;
            _from = _original;
            State = DraftState.None;
        }
    }

    private void Advance()
    {
        FileName = Next;
        _number++;
    }

    private string? ReadMark() => ReadMark(Mark);

    private static string? ReadMark(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    // Another editor may have kept something in that file since it was opened.
    private bool StillOurs() => IsStill(FileName, Text, _mark);

    private static bool IsStill(string fileName, string? text, string? mark)
    {
        try
        {
            return text is not null && text == File.ReadAllText(fileName) && mark == ReadMark(fileName + MarkEnd);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Keeps all of the text or leaves the last draft alone. Let the editor report a write error.</summary>
    public void Keep(string text)
    {
        var replaces = StillOurs();
        if (!replaces)
        {
            while (File.Exists(FileName) || File.Exists(Mark) || State == DraftState.Unreadable)
            {
                Advance();
                State = DraftState.None;
            }

            _mark = null;
        }

        var half = $"{FileName}.{Guid.NewGuid():N}.new";
        try
        {
            File.WriteAllText(half, text);
            if (_mark is null)
            {
                using (var stream = File.Open(Mark, FileMode.CreateNew, FileAccess.Write))
                {
                    stream.Write(Encoding.UTF8.GetBytes(_from));
                }

                _mark = _from;
            }

            File.Move(half, FileName, overwrite: replaces);
            Text = text;
            Problem = "";
            State = _from == _original ? DraftState.There : DraftState.ScriptChanged;
        }
        finally
        {
            File.Delete(half);
        }
    }

    /// <summary>
    /// Forgets the draft that the script on disk was chosen over, once that is saved. Otherwise the question
    /// about it would come each time.
    /// </summary>
    public void ForgetDeclined()
    {
        if (_declined is { } it && IsStill(it.FileName, it.Text, it.Mark))
        {
            File.Delete(it.FileName);
            File.Delete(it.FileName + MarkEnd);
        }

        _declined = null;
    }

    /// <summary>Forgets only what was read or kept here. Anything unread stays where it was.</summary>
    public void Forget()
    {
        if (StillOurs())
        {
            File.Delete(FileName);
            File.Delete(Mark);
            Text = _mark = null;
            State = DraftState.None;
        }
    }
}
