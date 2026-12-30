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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// The nick to have while away, such as ann|away for $N|away, and the usual one again when back. It goes by
/// what the server says, so it doesn't matter how one goes away. A nick that the user takes in between stays.
/// </summary>
internal sealed class AwayNick(ChatNetwork network)
{
    private string? _before;
    private string? _asked;
    private bool _isAsking;
    private Task? _recognizing;

    /// <summary>The nick that others know us by, while we have the one for being away. Otherwise null.</summary>
    public string? Usual => _asked is not null && IsNow(_asked) ? _before : null;

    // A bouncer may give us the away nick on connecting. Check once, never on every mention.
    private bool AlreadyAway()
    {
        if (Usual is not null)
        {
            return true;
        }

        if (network.Config.Nick is { Length: > 0 } own && !IsNow(own) && IsNow(Of(own)))
        {
            (_before, _asked) = (own, network.Nick);
            return true;
        }

        return false;
    }

    private string Text => (network.Config.AwayNick is { Length: > 0 } own ? own : network.App.Preferences.AwayNick).Trim();

    public void WentAway() => _ = network.WatchAsync(ChangeAsync());

    private async Task ChangeAsync()
    {
        var text = Text;
        var before = network.Nick;
        if (_isAsking || text.Length == 0 || network.HasNoNetwork || !await network.PrepareAsync(text)
            || !network.IsAway || !IsNow(before) || text != Text || _isAsking || AlreadyAway())
        {
            return;
        }

        var nick = Of(network.Nick);
        if (IsNow(nick))
        {
            return;
        }

        if (Variables.WhyNotNick(nick) is { } wrong)
        {
            network.Tell($"Kept your nick on {network.Title}. The away nick can't be used. {wrong}");
            return;
        }

        (_before, _asked, _isAsking) = (network.Nick, nick, true);
        Take(nick);
    }

    public void Returned() => _ = network.WatchAsync(ReturnAsync());

    private async Task ReturnAsync()
    {
        if (_recognizing is { IsCompleted: false } waiting)
        {
            await waiting;
            if (_recognizing != waiting || network.IsAway || !network.IsConnected)
            {
                return;
            }
        }

        // The server may not have answered yet when it was only for a moment.
        var nick = _isAsking ? _before : Usual;
        (_before, _asked, _isAsking) = (null, null, false);
        if (nick is not null)
        {
            Take(nick);
        }
    }

    /// <summary>We have another nick now, whoever asked for it.</summary>
    public void Changed()
    {
        _isAsking = false;
        _recognizing = null;
        if (Usual is null && Text.Length > 0 && network.Config.Nick is { Length: > 0 } own && !IsNow(own))
        {
            _recognizing = RecognizeAsync();
            _ = network.WatchAsync(_recognizing);
        }
    }

    private async Task RecognizeAsync()
    {
        var text = Text;
        var nick = network.Nick;
        if (await network.PrepareAsync(text) && text == Text && IsNow(nick) && !_isAsking)
        {
            AlreadyAway();
        }
    }

    public void Refused(string nick)
    {
        if (_isAsking && network.Names.Equals(nick, _asked))
        {
            (_before, _asked, _isAsking) = (null, null, false);
        }
    }

    /// <summary>The nick for being away. When it is too long for the server, our own part of it is what gets shorter.</summary>
    internal string Of(string nick)
    {
        var filled = Fill(nick);
        if (network.Rules.NickLength is { } most && filled.Length > most)
        {
            filled = Fill(nick[..Math.Max(1, nick.Length - (filled.Length - most))]);
            filled = filled[..Math.Min(most, filled.Length)];
        }

        return filled;
    }

    /// <summary>Whatever follows $N isn't part of the name, as so many put _away there.</summary>
    private string Fill(string nick) => string.Concat(Variables.Fill(
        Text.Replace("${N}", nick, StringComparison.Ordinal).Replace("$N", nick, StringComparison.Ordinal), network).Where(c => !char.IsWhiteSpace(c)));

    private bool IsNow(string nick) => network.Names.Equals(network.Nick, nick);

    private void Take(string nick) => _ = network.SendAsync(irc => irc.ChangeNickAsync(nick));
}
