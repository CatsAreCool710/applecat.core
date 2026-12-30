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

/// <summary>
/// A buffer with several channels shows it once when the same thing happens in more than one of them:
/// someone in both quits or has a new nick, and if the user wants it, joins or leaves both. The line
/// then says where it is from with the names of all of them.
/// </summary>
public sealed partial class Conversation
{
    /// <summary>Lines of parts that are shown with another part's line, and that line.</summary>
    private readonly Dictionary<ChatLine, ChatLine> _shownWith = [];

    /// <summary>The other way around: a line, and those that are shown with it.</summary>
    private readonly Dictionary<ChatLine, List<ChatLine>> _with = [];

    /// <summary>The line that this one is shown in here, which is itself for most.</summary>
    internal ChatLine ShownFor(ChatLine line) => _shownWith.GetValueOrDefault(line, line);

    /// <summary>The part whose line this is.</summary>
    internal Conversation? PartOf(ChatLine line) => _taken.GetValueOrDefault(line);

    /// <summary>It can be the same news as a line of another channel in the same buffer.</summary>
    internal bool MayBeShared(ChatLine line) => line.Kind == LineKind.Traffic && !Network.Preferences.GroupsTraffic
        && (line.Level is Levels.Quits or Levels.Nicks || (Network.Preferences.ShowsJoinsOnce && line.Level is Levels.Joins or Levels.Parts));

    /// <summary>Shows a line of a part with one that is here already and says the same. False when there is none.</summary>
    private bool ShowWith(Conversation part, ChatLine line, bool isNewest)
    {
        if (!part.MayBeShared(line) || !line.Group.IsEmpty)
        {
            return false;
        }

        // A quit comes once for all channels. Joining several takes a moment.
        var gap = TimeSpan.FromSeconds(line.Level is Levels.Joins or Levels.Parts ? 5 : 1);
        var place = isNewest ? Lines.Count : PlaceOf(line.Time);
        var near = Lines.Take(place).Reverse().TakeWhile(l => l.IsSeparator || line.Time - l.Time <= gap).Take(50)
            .Concat(Lines.Skip(place).TakeWhile(l => l.IsSeparator || l.Time - line.Time <= gap).Take(50));
        if (near.FirstOrDefault(l => IsSame(part, line, l)) is not { } shown)
        {
            return false;
        }

        // Neither goes into a group of its own channel, where the other one would be lost.
        line.IsApart = shown.IsApart = true;
        _shownWith[line] = shown;
        (_with.TryGetValue(shown, out var others) ? others : _with[shown] = []).Add(line);
        NameLine(shown);
        return true;
    }

    private bool IsSame(Conversation part, ChatLine line, ChatLine other) =>
        other.Kind == line.Kind && other.Level == line.Level && other.Text == line.Text && other.Group.IsEmpty && (other.Time - line.Time).Duration() <= TimeSpan.FromSeconds(5)
        && PartOf(other) is { } its && its != part && its.Network == part.Network
        && _with.GetValueOrDefault(other)?.Exists(l => PartOf(l) == part) != true;

    /// <summary>Says where a line is from, and all channels when it is about several.</summary>
    private void NameLine(ChatLine line)
    {
        if (_with.GetValueOrDefault(line) is not { } others)
        {
            line.From = PartName(_taken[line]);
            return;
        }

        var names = string.Join(", ", others.Prepend(line).Select(l => PartName(_taken[l])));
        foreach (var one in others.Prepend(line))
        {
            one.From = names;
        }
    }

    /// <summary>A line that others were shown with is gone from here, or one that was shown with another.</summary>
    /// <returns>Whether it had a place of its own here.</returns>
    private bool HadPlace(ChatLine line)
    {
        if (_shownWith.Remove(line, out var shown))
        {
            var left = _with[shown];
            left.Remove(line);
            if (left.Count == 0)
            {
                _with.Remove(shown);
            }

            NameLine(shown);
            return false;
        }

        return true;
    }

    /// <summary>Those that were shown with a line have to be seen without it now.</summary>
    private void ShowWithout(ChatLine line)
    {
        if (!_with.Remove(line, out var others))
        {
            return;
        }

        foreach (var other in others)
        {
            _shownWith.Remove(other);
        }

        foreach (var other in others)
        {
            if (_taken.Remove(other, out var part))
            {
                Put(part, other, isNewest: false);
            }
        }
    }
}

public sealed partial class ChatNetwork
{
    /// <summary>What is said once for all channels of a buffer, as soon as it is known for which.</summary>
    private readonly List<(Conversation Where, ChatLine Line)> _saidTogether = [];

    /// <summary>Says a line that nobody said, or waits for the same news from another channel in its buffer.</summary>
    private void Say(Conversation where, ChatLine line, bool isAnswer)
    {
        if (isAnswer || !where.IsPart || !where.MayBeShared(line))
        {
            App.Announcer.Line(where, line, isAnswer);
            return;
        }

        _saidTogether.Add((where, line));
        if (line.Level is Levels.Joins or Levels.Parts && _saidTogether.Count(s => s.Line.Level == line.Level) == 1)
        {
            // The server tells of each channel by itself.
            _ = WatchAsync(SayLaterAsync(line.Level));
        }
    }

    private async Task SayLaterAsync(Levels level)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(400), App.Clock);
        SayTogether(level);
    }

    private void SayTogether(Levels level)
    {
        var said = _saidTogether.Where(s => s.Line.Level == level).ToList();
        _saidTogether.RemoveAll(s => s.Line.Level == level);
        foreach (var same in said.GroupBy(s => (s.Where.Buffer, s.Where.Buffer.ShownFor(s.Line))))
        {
            // One of the channels can be muted, and another not.
            var (where, line) = same.FirstOrDefault(s => App.Announcer.Speaks(s.Where, s.Line), same.First());
            App.Announcer.Line(where, line);
        }
    }

    /// <summary>The last line of a channel is shown with another one's, which had the sound already.</summary>
    private bool HadSound(Conversation where, string text) =>
        where.IsPart && where.Lines.LastOrDefault() is { } line && line.Text == text && where.Buffer.ShownFor(line) is { } shown && shown != line
        && where.Buffer.PartOf(shown) is { } first && App.IsHeard(first);
}
