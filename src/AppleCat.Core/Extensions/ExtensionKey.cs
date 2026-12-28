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

namespace AppleCat.Core.Extensions;

/// <summary>What a site said about a key.</summary>
/// <param name="Works">Whether it took it, or null when that couldn't be found out.</param>
/// <param name="Text">More about it, such as what the key gives, or why it couldn't be tried.</param>
public sealed record KeyCheck(bool? Works, string Text = "");

/// <summary>
/// A key of the user's own for a site, such as an API key. The user signs in on the site's page, in
/// the browser, and pastes the key into a window of AppleCat's. No extension ever asks for the
/// password of an account.
/// </summary>
/// <param name="Service">What the key is for, such as Sensibo.</param>
public sealed record ExtensionKey(string Service)
{
    /// <summary>The name of the setting that has it.</summary>
    public string Name { get; init; } = "api_key";

    /// <summary>What it is called, within a sentence.</summary>
    public string What { get; init; } = "API key";

    /// <summary>The page where the user gets one.</summary>
    public Uri? Page { get; init; }

    /// <summary>What to know before giving it, such as what someone could do with it.</summary>
    public string About { get; init; } = "";

    /// <summary>The command of the extension that gets the words signin and signout. There is no command for all extensions together.</summary>
    public string Command { get; init; } = "";

    /// <summary>It works without one too.</summary>
    public bool IsOptional { get; init; }

    /// <summary>Asks the site whether a key works, before it is kept.</summary>
    public Func<string, Task<KeyCheck>>? Check { get; init; }
}

/// <summary>A key that an extension uses, as the user gave it.</summary>
public sealed class SiteKey
{
    private readonly Extension _extension;
    private readonly Func<string> _read;

    internal SiteKey(Extension extension, ExtensionKey about, ExtensionSetting setting)
    {
        (_extension, About, Setting) = (extension, about, setting);
        _read = extension.AddSetting(setting);
    }

    public ExtensionKey About { get; }

    public ExtensionSetting Setting { get; }

    /// <summary>The key, or empty.</summary>
    public string Value => _read().Trim();

    public bool IsThere => Value.Length > 0;

    /// <summary>What to tell the user when there is none.</summary>
    public string Missing => $"{About.Service} needs an {About.What}. {How}";

    /// <summary>What to tell the user when the site doesn't take it any more.</summary>
    public string Refused => $"{About.Service} didn't accept the {About.What}. {How}";

    private string How => About.Command.Length > 0 ? $"/{About.Command} signin takes one" + (About.Page is null ? "" : ", and opens the page where you get it")
        : $"It goes in the settings of {_extension.Title}";

    /// <summary>Opens the page, asks for the key and tries it. One that the site refuses doesn't replace one that worked.</summary>
    /// <param name="given">The key, when the user typed it with the command.</param>
    public async Task<bool> SignInAsync(string given = "")
    {
        if (given.Length == 0)
        {
            var steps = About.Page is null ? $"Paste your {About.What} here."
                : $"A page of {About.Service} opens in your browser. Sign in there, copy the {About.What}, then come back to this window and paste it.";
            if (About.Page is { } page)
            {
                _extension.Browse(page);
            }

            var answers = await _extension.AskAsync(new Question(
                $"Sign in to {About.Service}", steps + (About.About.Length > 0 ? " " + About.About : ""), [new(About.Name, About.What) { Kind = ExtensionSettingKind.Secret }])
            { Yes = "Save" });
            given = answers is [var typed] ? typed : "";
        }

        if (_extension.IsUnloaded)
        {
            return false;
        }

        if (given.Trim() is not { Length: > 0 } key)
        {
            return Tell(IsThere ? $"The {About.What} stays as it was" : $"There is no {About.What} yet" + (About.Command.Length > 0 ? $". You can also type it after /{About.Command} signin" : ""), false);
        }

        if (key.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            return Tell($"That isn't one {About.What}: it has a space in it", false);
        }

        var check = About.Check is { } ask ? await ask(key) : new KeyCheck(true);
        if (_extension.IsUnloaded || check.Works == false)
        {
            return Tell($"{About.Service} didn't accept that {About.What}" + (IsThere ? ", so the one before stays" : ""), false);
        }

        if (_extension.Change(Setting, key) is { } problem)
        {
            return Tell(problem, false);
        }

        var more = check.Text.Length > 0 ? ". " + check.Text : "";
        return Tell(check.Works is null ? $"The {About.What} is saved, but couldn't be tried{more}"
            : About.Check is null ? $"The {About.What} is saved{more}" : $"The {About.What} works and is saved{more}", true);
    }

    /// <summary>Forgets the key. The site still knows it until the user ends it there.</summary>
    public bool SignOut()
    {
        if (!IsThere)
        {
            return Tell($"There is no {About.What} for {About.Service}", false);
        }

        return _extension.Change(Setting, "") is { } problem ? Tell(problem, false)
            : Tell($"The {About.What} is deleted from this computer" + (About.Page is { } page ? $". To end it everywhere, delete it at {page.Host}{page.AbsolutePath.TrimEnd('/')} too" : ""), true);
    }

    private bool Tell(string text, bool isDone)
    {
        _extension.App.Announcer.Answer(text);
        return isDone;
    }

    /// <summary>Whether words after a command are for signing in or out.</summary>
    internal static bool IsWord(string word) => word.Equals("signin", StringComparison.OrdinalIgnoreCase) || word.Equals("signout", StringComparison.OrdinalIgnoreCase);
}
