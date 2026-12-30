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

using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>
/// What becomes of a link that the user opens. Every program asks <see cref="ChatApp.OpeningOf"/> for it,
/// wherever the link came from, so that all of them open the same ones and ask about the same ones.
/// </summary>
public sealed record LinkOpening
{
    /// <summary>What to open. It can be less than the link had, so nothing else is opened.</summary>
    public required string Target { get; init; }

    /// <summary>AppleCat opens it itself, because it goes to a chat server. All others go to another program.</summary>
    public bool IsHere { get; init; }

    /// <summary>What to ask first, or null. No is the safe answer.</summary>
    public string? Question { get; init; }

    /// <summary>Why it isn't opened at all, or null.</summary>
    public string? Problem { get; init; }

    private const string Refused = "That link can't be opened";

    /// <summary>These may stand in an e-mail address beside letters and digits. Mail programs could take others for more than an address.</summary>
    private const string MailSigns = ".+-_=~!$&'*/^`{|}";

    /// <param name="target">The link.</param>
    /// <param name="isGuarded">Whether the user is asked about links that may be fake.</param>
    /// <param name="trusted">Sites that nothing is asked about.</param>
    /// <param name="unwanted">Sites that are always asked about.</param>
    public static LinkOpening For(string target, bool isGuarded = true, IReadOnlyList<string>? trusted = null, IReadOnlyList<string>? unwanted = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!Links.IsSafe(target) || !Uri.TryCreate(target, UriKind.Absolute, out var link))
        {
            return Refuse(Refused);
        }

        var isHere = false;
        var isUnusual = false;
        switch (link.Scheme)
        {
            case "mailto":
                if (MailOf(link) is not { } mail)
                {
                    return Refuse($"{Refused}, because it isn't to one e-mail address");
                }

                target = mail;
                break;
            case "irc" or "ircs":
                if (IrcLink.Parse(target) is null)
                {
                    return Refuse($"{Refused}, because {(link.Host.Length == 0 ? "it names no server" : "its channel can't have such a name")}");
                }

                isHere = true;
                break;
            case "ftp" or "gemini":
                if (link.Host.Length == 0)
                {
                    return Refuse($"{Refused}, because it names no site");
                }

                isUnusual = !LinkGuard.IsAnyOf(link, trusted) || LinkGuard.IsAnyOf(link, unwanted);
                break;
        }

        var question = isGuarded && LinkGuard.Check(target, trusted, unwanted) is { } warning ? warning.QuestionAbout(isUnusual ? $"This {link.Scheme} link opens in another program." : "")
            : isUnusual ? $"This {link.Scheme} link goes to {LinkGuard.SiteOf(link)} and opens in another program. Open it?" : null;
        return new() { Target = target, IsHere = isHere, Question = question };

        LinkOpening Refuse(string why) => new() { Target = target, Problem = why };
    }

    /// <summary>Only who it is to. A link could also bring a text or a file to send. Null when that isn't one address.</summary>
    private static string? MailOf(Uri link)
    {
        var address = link.OriginalString[(link.OriginalString.IndexOf(':', StringComparison.Ordinal) + 1)..].Split('?', '#')[0];
        if (Uri.UnescapeDataString(address).Split('@') is not [{ Length: > 0 } name, { Length: > 0 } site]
            || !name.All(c => char.IsLetterOrDigit(c) || MailSigns.Contains(c, StringComparison.Ordinal))
            || !site.All(c => char.IsLetterOrDigit(c) || c is '.' or '-'))
        {
            return null;
        }

        return $"mailto:{Uri.EscapeDataString(name).Replace("%2B", "+", StringComparison.Ordinal)}@{site}";
    }
}

public sealed partial class ChatApp
{
    /// <summary>What to do with a link that the user wants to open: what to ask first, and which program opens it.</summary>
    public LinkOpening OpeningOf(string target) => LinkOpening.For(target, Preferences.GuardsLinks, Preferences.TrustedSites, Preferences.UnwantedSites);
}
