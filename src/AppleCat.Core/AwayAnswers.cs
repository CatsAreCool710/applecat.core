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
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// Tells those who write to the user privately that the user is away, each of them once until the
/// user is back. It goes as a notice, which programs must never answer by themselves, and notices
/// aren't answered here either, so two programs can't go on answering each other.
/// </summary>
internal sealed class AwayAnswers(ChatNetwork network)
{
    private readonly List<(string Nick, long At)> _told = [];
    private readonly Queue<long> _answered = [];

    /// <summary>The user is back, so everyone can be told anew.</summary>
    public void Returned() => _told.Clear();

    /// <summary>Something was written to someone, from here or another device, so they know that somebody is there.</summary>
    public void Wrote(string nick)
    {
        if (network.IsAway || network.WasAway)
        {
            Told(nick);
        }
    }

    public void Renamed(string before, string after)
    {
        if (_told.FindIndex(t => network.Names.Equals(t.Nick, before)) is >= 0 and var at && !Knows(after))
        {
            _told.Add((after, _told[at].At));
        }
    }

    /// <summary>Answers a private message that the user sees, if the user wants that and it is from a person.</summary>
    public void Arrived(MessageEvent message)
    {
        var (app, p, nick) = (network.App, network.Preferences, message.Sender.Name);
        if (!p.AnswersWhenAway || !network.IsAway || message.Kind == MessageKind.Notice || message.IsHistory || message.IsPrivateInChannel || message.RelayedBy is not null
            || app.Clock.GetUtcNow() - message.Time > TimeSpan.FromMinutes(p.AwayAnswerNewerThanMinutes) || Knows(nick) || !IsPerson(message) || network.Otr.StateOf(nick) != OtrState.Off || network.Fish.HasLostKey(nick))
        {
            return;
        }

        while (_answered.TryPeek(out var first) && app.Clock.GetElapsedTime(first) >= TimeSpan.FromSeconds(p.AwayAnswerSpanSeconds))
        {
            _answered.Dequeue();
        }

        var text = ChatNetwork.OneLine(Variables.Compose(p.AwayAnswer, network, network.Find(nick)).Text);
        if (_answered.Count >= p.AwayAnswersAtMost || text.Length == 0)
        {
            return;
        }

        _answered.Enqueue(app.Clock.GetTimestamp());
        Told(nick);

        // Not SayToAsync, where scripts could take it for something that the user wrote.
        _ = network.SendAsync(irc => irc.SayAsync(nick, text, MessageKind.Notice));
    }

    private void Told(string nick)
    {
        _told.RemoveAll(t => network.Names.Equals(t.Nick, nick));
        _told.Add((nick, network.App.Clock.GetTimestamp()));
    }

    /// <summary>They know that the user is away, and it isn't time to tell them again.</summary>
    private bool Knows(string nick) => _told.Exists(t => network.Names.Equals(t.Nick, nick)
        && (network.Preferences.AwayAnswerAgainMinutes == 0 || network.App.Clock.GetElapsedTime(t.At) < TimeSpan.FromMinutes(network.Preferences.AwayAnswerAgainMinutes)));

    private bool IsPerson(MessageEvent message) =>
        message is { IsFromBot: false, Sender.Name: var nick } && !nick.Contains('.', StringComparison.Ordinal)
        && !LineRedactor.IsKnownService(nick) && !network.IsBridge(nick) && !network.Names.Equals(nick, network.Nick)
        && !network.Conversations.Any(c => c.FindPerson(nick)?.Member.User.IsBot == true);
}
