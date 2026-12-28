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

using System.Text;
using AppleCat.Core.Extensions;
using AppleCat.Irc.Session;
using Jint;
using Jint.Native.Json;

namespace AppleCat.Core;

/// <summary>What /debug shows while it goes on: the events that scripts get, and the sounds with why they didn't play.</summary>
internal sealed class Debugging
{
    private Conversation? _events;
    private string _only = "";
    private Conversation? _sounds;
    private Engine? _engine;

    public bool ShowsEvents => _events is not null;

    public bool ShowsSounds => _sounds is not null;

    /// <summary>Shows events there from now on, all of them or one kind. Null for none.</summary>
    public void ShowEvents(Conversation? where, string only = "") => (_events, _only) = (where, only);

    public void ShowSounds(Conversation? where) => _sounds = where;

    internal void Happened(ChatNetwork network, IrcEvent happened)
    {
        if (_events is not { } where)
        {
            return;
        }

        var name = EventKinds.NameOf(happened);
        if (_only.Length > 0 && !name.Equals(_only, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // As a script would get it.
        _engine ??= new Engine();
        var written = new JsonSerializer(_engine).Serialize(ScriptValues.ToScript(_engine, happened)).ToString();
        where.Network.App.Write(where, [$"{name} on {network.Title}: {written}"], isSpoken: false);
    }

    /// <summary>A sound that played, or why it didn't.</summary>
    internal void Sounded(string name, string? whyNot)
    {
        if (_sounds is { } where)
        {
            where.Network.App.Write(where, [whyNot is null ? $"Sound {name} played" : $"Sound {name} didn't play: {whyNot}"], isSpoken: false);
        }
    }

    /// <summary>The characters of a text that aren't what they seem, or can't be seen at all.</summary>
    public static IEnumerable<string> Characters(string text)
    {
        var place = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            place++;
            if (About(rune) is { } about)
            {
                yield return $"{place}: U+{rune.Value:X4}, {about}";
            }
        }
    }

    private static string? About(Rune rune) => rune.Value switch
    {
        0x02 => "bold",
        0x03 => "color",
        0x04 => "color by its number",
        0x0F => "end of formatting",
        0x11 => "fixed width",
        0x16 => "reversed colors",
        0x1D => "italic",
        0x1E => "strikethrough",
        0x1F => "underline",
        < 0x20 or 0x7F => "a control character",
        < 0x7F => null,
        0xA0 => "a space that doesn't break",
        0xAD => "a soft hyphen, hidden",
        0x200B => "a space without width, hidden",
        0x200C => "keeps letters apart, hidden",
        0x200D => "joins characters, hidden",
        0x200E or 0x200F or 0x061C or (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069) => "changes the direction of the text, hidden",
        0x2060 or 0xFEFF => "a joiner without width, hidden",
        >= 0xFE00 and <= 0xFE0F => "says how the one before looks, hidden",
        >= 0xE0000 and <= 0xE007F => "a tag, hidden",
        >= 0x370 and <= 0x3FF => $"{rune}, Greek",
        >= 0x400 and <= 0x52F => $"{rune}, Cyrillic",
        >= 0xFF01 and <= 0xFF5E => $"{rune}, a wide form",
        _ => Rune.GetUnicodeCategory(rune) switch
        {
            System.Globalization.UnicodeCategory.Format => "hidden",
            System.Globalization.UnicodeCategory.OtherNotAssigned or System.Globalization.UnicodeCategory.PrivateUse => "without a meaning for everyone",
            System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.EnclosingMark => "a mark on the one before",
            System.Globalization.UnicodeCategory.SpaceSeparator => "a kind of space",
            _ => rune.ToString(),
        },
    };
}
