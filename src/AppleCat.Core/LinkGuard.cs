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
using System.Globalization;
using System.Text;
using AppleCat.Irc.Protocol;
using Meziantou.Framework;

namespace AppleCat.Core;

/// <summary>Why a link may pretend to go somewhere else.</summary>
/// <param name="Site">Where it really goes, in letters that can't be mistaken.</param>
/// <param name="Reason">What is wrong with it, as a sentence.</param>
public sealed record LinkWarning(string Site, string Reason)
{
    /// <summary>What to ask before opening it. No is the safe answer.</summary>
    public string Question => $"This link may be fake.\n\nIt goes to {Site}.\n\n{Reason}\n\nOpen it anyway?";

    /// <summary>What to tell when it was copied.</summary>
    public string Notice => $"Careful, this link may be fake. It goes to {Site}. {Reason}";
}

/// <summary>
/// Finds links that look or sound as if they went to another site: with letters of another alphabet
/// that look like ordinary ones, or with a site's name in front of an @. Which letters look alike is
/// Unicode's own list.
/// </summary>
public static class LinkGuard
{
    private static readonly IdnMapping Names = new() { AllowUnassigned = true };

    /// <summary>These are written together with Latin letters every day.</summary>
    private static readonly UnicodeScript[] EastAsian = [UnicodeScript.Han, UnicodeScript.Hiragana, UnicodeScript.Katakana, UnicodeScript.Hangul, UnicodeScript.Bopomofo];

    /// <summary>What is wrong with a link, or null when nothing is.</summary>
    public static LinkWarning? Check(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Uri.TryCreate(target, UriKind.Absolute, out var link) || link.Host.Length == 0)
        {
            return null;
        }

        var site = PlainNameOf(link);
        if (link.UserInfo.Length > 0 && (link.Scheme is "http" or "https" || link.UserInfo.Contains('.', StringComparison.Ordinal)))
        {
            // Browsers take it as a user name, which hardly any site has a use for.
            var front = Uri.UnescapeDataString(link.UserInfo.Split(':')[0]);
            return new(site, $"\"{Wording.Shorten(Visible(front), 80)}\" in front of the @ is only a user name, and not the site.");
        }

        var name = ShownNameOf(link.Host);
        if (target.Any(IsTurning) || name.EnumerateRunes().Any(IsHidden))
        {
            return new(site, "It has invisible characters, which can make it look like another one.");
        }

        var labels = name.Split('.');
        return !Array.Exists(labels, l => IsDeceptive(l, labels[^1])) ? null
            : new(site, Plain(name) is var seen && Ascii.IsValid(seen) && !seen.Equals(name, StringComparison.OrdinalIgnoreCase)
                ? $"Its name looks like {seen}, but has letters of another alphabet."
                : "Its name has letters of another alphabet that look like ordinary ones.");
    }

    /// <summary>The first link in a text that something is wrong with, or null.</summary>
    public static LinkWarning? CheckText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Links.Find(text, ServerRules.Default).Where(l => !l.IsChannel).Select(l => Check(l.Target)).FirstOrDefault(w => w is not null);
    }

    private static bool IsDeceptive(string label, string ending)
    {
        if (Ascii.IsValid(label))
        {
            return false;
        }

        var scripts = label.EnumerateRunes().Select(UnicodeScripts.GetScript).Where(s => s is not (UnicodeScript.Common or UnicodeScript.Inherited)).Distinct().ToImmutableArray();
        if (scripts.Length > 1)
        {
            return !scripts.All(s => s == UnicodeScript.Latin || EastAsian.Contains(s));
        }

        if (scripts is [UnicodeScript.Latin])
        {
            // Accents are ordinary. Letters such as the script g, which only phonetics uses, are not.
            return label.EnumerateRunes().Any(r => !r.IsAscii && !IsTurkish(r, ending) && r.ToString() is var letter && letter.IsNormalized(NormalizationForm.FormD)
                && Plain(letter) is { Length: 1 } seen && char.IsAsciiLetterOrDigit(seen[0]));
        }

        // A whole name in another alphabet is ordinary, unless all of it could be ordinary letters too. Under
        // an ending in that alphabet nobody expects those.
        return Ascii.IsValid(ending) && Plain(label) is var whole && Ascii.IsValid(whole) && whole.Any(char.IsAsciiLetter);
    }

    /// <summary>The i without a dot is a letter like any other in Turkey and Azerbaijan.</summary>
    private static bool IsTurkish(Rune letter, string ending) => letter.Value == 0x131 && ending is "tr" or "az";

    /// <summary>Turns the direction of text around, so that an address reads backwards.</summary>
    private static bool IsTurning(char c) => c is '\u200E' or '\u200F' or '\u061C' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>Two of these join letters in Arabic and Indian names, where they belong.</summary>
    private static bool IsHidden(Rune r) => UnicodeProperties.IsDefaultIgnorable(r.Value) && r.Value is not (0x200C or 0x200D);

    /// <summary>The name as people see it, also when it was written as xn--.</summary>
    private static string ShownNameOf(string host)
    {
        try
        {
            return Names.GetUnicode(host).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return host.ToLowerInvariant();
        }
    }

    /// <summary>With ordinary letters for others that look like them. Unicode's list has some for ordinary ones too, such as rn for m.</summary>
    private static string Plain(string text) => string.Concat(text.EnumerateRunes().Select(r => r.IsAscii ? r.ToString() : Unicode.ReplaceConfusablesCharacters(r.ToString())));

    private static string PlainNameOf(Uri link)
    {
        try
        {
            return link.IdnHost.Trim('[', ']');
        }
        catch (Exception e) when (e is ArgumentException or UriFormatException)
        {
            return Visible(link.Host);
        }
    }

    private static string Visible(string text) => string.Concat(text.EnumerateRunes().Where(r => !Rune.IsControl(r) && !UnicodeProperties.IsDefaultIgnorable(r.Value)));
}
