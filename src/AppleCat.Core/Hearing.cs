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

using System.Collections.Concurrent;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>
/// What took the last text that was spoken, and what wasn't spoken or had no sound, with the reason. It is
/// always kept, so that it is there when somebody asks why they heard nothing. Only in memory: it has texts.
/// </summary>
public sealed class Hearing
{
    /// <summary>As many kinds of things, each with how often it was.</summary>
    private const int Most = 500;

    private readonly ChatApp _app;
    private readonly Dictionary<(string Place, string Sound, bool IsChat, string Why), Entry> _held = [];

    /// <summary>What the program reported from its own threads.</summary>
    private readonly ConcurrentQueue<(string Text, string Sound, string Why, DateTimeOffset At)> _reported = [];
    private volatile Taking? _taken;
    private DateTimeOffset? _spokenAt;
    private Conversation? _shownIn;

    internal Hearing(ChatApp app) => _app = app;

    // ---- For the programs. These can be called from any thread, and cost next to nothing.

    /// <summary>A text was taken by this screen reader or voice, such as "NVDA" or "the fallback voice".</summary>
    public void TakenBy(string voice) => _taken = new Taking(voice, _app.Clock.GetUtcNow());

    /// <summary>Nothing took a text that was to be spoken. Why is the end of a sentence, such as "no screen reader is running".</summary>
    public void NotTaken(string text, string why) => Report(text, "", why);

    /// <summary>A sound couldn't be played after all. It has the name of its file, such as "mention", and why is such as "the sound card is in use".</summary>
    public void NotPlayed(string sound, string why) => Report("", sound, why);

    private void Report(string text, string sound, string why)
    {
        if (_reported.Count < Most)
        {
            _reported.Enqueue((text, sound, why, _app.Clock.GetUtcNow()));
        }
    }

    // ---- From what decides about speech and sounds.

    /// <summary>A text went to the program to be spoken.</summary>
    internal void Spoke() => _spokenAt = _app.Clock.GetUtcNow();

    /// <summary>A line wasn't spoken.</summary>
    /// <param name="age">How old the network says it is, when that is the reason.</param>
    internal void NotSpoken(Conversation? where, ChatLine line, string why, TimeSpan? age = null) =>
        Add(where is null ? "" : Place(where.Title, where.Network), "", line, "", why, _app.Clock.GetUtcNow(), age);

    /// <summary>A text wasn't spoken, maybe about something encrypted, which is then left out.</summary>
    internal void NotSpoken(Conversation? where, string text, string why)
    {
        if (text.Length > 0)
        {
            Add(where is null ? "" : Place(where.Title, where.Network), "", null, (where ?? _app.Current)?.HasSecrets == true ? Secret : text, why, _app.Clock.GetUtcNow());
        }
    }

    /// <summary>A message that isn't shown either, so what it says isn't told.</summary>
    internal void NotSpoken(ChatNetwork network, MessageEvent e, string why)
    {
        if (!e.IsHistory)
        {
            Add(Place(e.Conversation ?? network.Title, network), "", null, e.IsOwn ? "your message" : $"a message from {e.Sender.Name}", why, _app.Clock.GetUtcNow());
        }
    }

    internal void NotSounded(Conversation? where, string sound, string why) =>
        Add(where is null ? "" : Place(where.Title, where.Network), sound, null, "", why, _app.Clock.GetUtcNow());

    private const string Secret = "something in an encrypted chat";

    private string Place(string title, ChatNetwork network) => _app.Networks.Count > 1 && title != network.Title ? $"{title} on {network.Title}" : title;

    private void Add(string place, string sound, ChatLine? line, string text, string why, DateTimeOffset at, TimeSpan? age = null)
    {
        var key = (place, sound, line?.IsChat == true, why);
        if (!_held.TryGetValue(key, out var entry))
        {
            if (_held.Count >= Most)
            {
                // The oldest of the most usual reason, so that one busy place doesn't push out the others.
                _held.Remove(_held.GroupBy(h => (h.Key.Sound, h.Key.Why)).MaxBy(g => g.Count())!.MinBy(h => h.Value.At).Key);
            }

            _held[key] = entry = new Entry(place, sound, why) { Since = at };
        }

        (entry.Line, entry.Text, entry.At, entry.Age) = (line, text, at, age);
        entry.Count++;
        if (_shownIn is { } shown)
        {
            // Not as an answer, which would be held back too in a command that is hidden.
            shown.Add(shown.Network.NewLine(LineKind.Info, Levels.ClientCrap, entry.ToString(), shown.Network.Present));
            _app.Trim(shown);
        }
    }

    internal bool IsShown => _shownIn is not null;

    /// <summary>Shows each further one there as it happens. Null for none.</summary>
    internal void Show(Conversation? where) => _shownIn = where;

    /// <summary>Takes in what the program reported.</summary>
    internal void Tick()
    {
        while (_reported.TryDequeue(out var one))
        {
            Add("", one.Sound, null, one.Sound.Length > 0 ? "" : _app.Announcer.WasPlain(one.Text) ? one.Text : Secret, one.Why, one.At);
        }
    }

    /// <summary>What speaks, and whether anything wants quiet. It has no texts, so it can be in a report.</summary>
    internal IEnumerable<string> Now()
    {
        yield return _taken is { } taken
            ? $"{taken.By} took a text at {_app.Wording.Time(taken.At)}" + (_spokenAt is { } last && last - taken.At > TimeSpan.FromSeconds(5) ? $", but not the last one, from {_app.Wording.Time(last)}" : ", the last one")
            : _spokenAt is { } at ? $"The last text was spoken at {_app.Wording.Time(at)}. This program doesn't say what took it" : "Nothing was spoken yet";
        var quiet = _app.Quiet;
        yield return (quiet.SystemMutesSounds, quiet.SystemMutesSpeech) switch
        {
            (true, true) => "The system is quiet, which holds back speech and sounds",
            (true, _) => "The system is quiet, which holds back sounds",
            (_, true) => "The system is quiet, which holds back speech",
            _ => "The system isn't quiet, or AppleCat doesn't follow it",
        };
        yield return quiet.Text;
        if (_app.AutoAway.IsLocked)
        {
            yield return "The computer is locked";
        }
    }

    /// <summary>The last things that were held back, with at least one for each reason as long as there is room.</summary>
    internal (IReadOnlyList<string> Lines, int All) Held(int most)
    {
        Tick();
        var lines = _held.Values.OrderByDescending(e => e.At).GroupBy(e => (e.Sound, e.Why)).SelectMany(g => g.Index())
            .OrderBy(e => e.Index).ThenByDescending(e => e.Item.At).Take(most).Select(e => e.Item).OrderBy(e => e.At)
            .Select(e => $"{_app.Wording.Time(e.At)} {e}" + (e.Count > 1 ? $". {e.Count} times since {_app.Wording.Time(e.Since)}" : "")).ToList();
        return (lines, _held.Count);
    }

    private sealed record Taking(string By, DateTimeOffset At);

    private sealed class Entry(string place, string sound, string why)
    {
        public string Sound => sound;

        public string Why => why;

        public ChatLine? Line { get; set; }

        public string Text { get; set; } = "";

        public DateTimeOffset At { get; set; }

        public DateTimeOffset Since { get; init; }

        public TimeSpan? Age { get; set; }

        public int Count { get; set; }

        public override string ToString()
        {
            var what = sound.Length > 0 ? $"Sound {sound} not played" : $"Not spoken: {(Line is { } line ? About(line) : Wording.Shorten(Text))}";
            var age = Age is not { } old ? "" : old < TimeSpan.FromMinutes(1) ? ", less than a minute old" : $", {Wording.Count((int)Math.Min(old.TotalMinutes, int.MaxValue), "minute", "minutes")} old";
            return $"{(place.Length > 0 ? $"{place}: " : "")}{what}. Why: {why}{age}";
        }

        private static string About(ChatLine line)
        {
            var who = line.IsOwn ? "your message" : $"{(line.IsSecret ? "an encrypted message" : line.IsDeleted ? "a deleted message" : "message")} from {line.Sender}";
            return !line.IsChat ? line.IsSecret ? Secret : Wording.Shorten(line.PlainText) : line.IsSecret || line.IsDeleted ? who : $"{who}, {Wording.Shorten(line.PlainText)}";
        }
    }
}
