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
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Finds a nick or another word in a message.</summary>
public static partial class Mentions
{
    public static bool IsIn(string text, string nick, IEnumerable<string> words, CaseMapping mapping)
    {
        var plain = Irc.Text.FormattedText.Strip(text);
        return Has(mapping.Fold(plain), mapping.Fold(nick), StringComparison.Ordinal) || words.Any(w => Has(plain, w.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether a message is for someone by this nick. A nick with only signs added, such as `ann` or
    /// ann-, still means ann, and "ann: hi" also reaches ann_, unless someone else has that very nick.
    /// Links and channels that have the nick in them don't count.
    /// </summary>
    /// <param name="isTaken">Whether someone else here has a nick.</param>
    /// <param name="isStartOnly">Only at the start counts, where people write whom they mean.</param>
    public static bool IsFor(string text, string nick, CaseMapping mapping, Func<string, bool> isTaken, bool isStartOnly = false)
    {
        ArgumentNullException.ThrowIfNull(isTaken);
        if (nick.Length == 0)
        {
            return false;
        }

        var plain = Irc.Text.FormattedText.Strip(text).TrimStart();
        var bare = nick.Trim(Signs);
        if (bare.Length > 0 && bare != nick && AddressedTo(plain).Any(n => mapping.Fold(n) == mapping.Fold(bare) && !isTaken(n)))
        {
            return true;
        }

        var links = isStartOnly ? [] : Links.Find(plain, ServerRules.Default);
        var (folded, wanted) = (mapping.Fold(plain), mapping.Fold(nick));
        for (var i = folded.IndexOf(wanted, StringComparison.Ordinal); i >= 0; i = i + 1 < folded.Length ? folded.IndexOf(wanted, i + 1, StringComparison.Ordinal) : -1)
        {
            // All of the word that it is in.
            var (start, end) = (i, i + wanted.Length);
            while (start > 0 && IsNickLetter(plain[start - 1]))
            {
                start--;
            }

            while (end < plain.Length && IsNickLetter(plain[end]))
            {
                end++;
            }

            // Brackets can be punctuation around a name, or part of someone else's nick.
            var (first, last) = (start, end);
            while (first > 0 && CanBeInNick(plain[first - 1]))
            {
                first--;
            }

            while (last < plain.Length && CanBeInNick(plain[last]))
            {
                last++;
            }

            if ((first != start || last != end) && isTaken(plain[first..last]))
            {
                continue;
            }

            var isOnlySigns = plain[start..i].All(Signs.Contains) && plain[(i + wanted.Length)..end].All(Signs.Contains);
            if (isOnlySigns && (end - start == wanted.Length || !isTaken(plain[start..end]))
                && (!isStartOnly || start == 0 || (start == 1 && plain[0] == '@') || AddressedTo(plain).Contains(plain[start..end]))
                && !links.Any(l => i >= l.Start && i < l.Start + l.Length))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly char[] Signs = ['_', '-', '|', '`'];

    /// <summary>The nicks that a message starts with, as in "ann: hi", "@ann, hi" and "ann, bob: hi".</summary>
    private static IEnumerable<string> AddressedTo(string plain)
    {
        for (var i = 0; i < plain.Length;)
        {
            var end = plain.IndexOfAny([':', ',', ' '], i);
            if (end <= i || plain[end] == ' ')
            {
                yield break;
            }

            yield return plain[i..end].TrimStart('@');
            i = end + 1;
            while (plain[end] == ',' && i < plain.Length && plain[i] == ' ')
            {
                i++;
            }

            if (plain[end] == ':')
            {
                yield break;
            }
        }
    }

    private static bool Has(string text, string word, StringComparison how)
    {
        if (word.Length == 0)
        {
            return false;
        }

        if (word.Contains('*', StringComparison.Ordinal))
        {
            // Such as *help*, which is in "helpful" too.
            return Patterns.GetOrAdd(word, PatternOf).IsMatch(text);
        }

        for (var i = text.IndexOf(word, how); i >= 0; i = i + 1 < text.Length ? text.IndexOf(word, i + 1, how) : -1)
        {
            // "ann" isn't in "anna", nor in "ann-marie" or "ann_", which are nicks of their own.
            if ((i == 0 || !IsNickLetter(text[i - 1])) && (i + word.Length == text.Length || !IsNickLetter(text[i + word.Length])))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly ConcurrentDictionary<string, Regex> Patterns = new();

    /// <summary>A star is any letters and signs up to a space. This kind of pattern takes no longer for text that is made to be slow.</summary>
    private static Regex PatternOf(string word) => new(
        $@"(?:^|[^\p{{L}}\p{{N}}_\-|`]){string.Join(@"\S*", word.Split('*').Select(Regex.Escape))}(?:$|[^\p{{L}}\p{{N}}_\-|`])",
        RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool CanBeInNick(char c) => IsNickLetter(c) || c is '[' or ']' or '{' or '}' or '\\' or '^' or '~';

    private static bool IsNickLetter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '|' or '`';
}

/// <summary>A piece of text that is a link: a web address, or a channel to join.</summary>
public readonly record struct Link(int Start, int Length, string Target, bool IsChannel);

/// <summary>Finds links in plain text.</summary>
public static partial class Links
{
    /// <summary>Puts "link", or which site it goes to, where a link is.</summary>
    internal static string Shorten(string text, bool keepsSite, Func<string, LinkWarning?>? check = null) => Web().Replace(text, match =>
    {
        var length = Trimmed(match.Value);
        var target = match.Value[..length];
        if (check?.Invoke(target) is { } warning)
        {
            // Without the address, nobody would notice.
            return $"link that may be fake, to {warning.Site}{match.Value[length..]}";
        }

        var site = keepsSite && Uri.TryCreate(target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + target : target, UriKind.Absolute, out var uri)
            ? " to " + (uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host) : "";
        return $"link{site}{match.Value[length..]}";
    });

    public static ImmutableArray<Link> Find(string text, ServerRules rules, bool hasMail = false)
    {
        var found = ImmutableArray.CreateBuilder<Link>();
        foreach (Match match in Web().Matches(text))
        {
            var length = Trimmed(match.Value);
            var target = match.Value[..length];
            if (target.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                target = "https://" + target;
            }

            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Host.Length > 0)
            {
                found.Add(new Link(match.Index, length, target, false));
            }
        }

        foreach (Match match in hasMail ? Mail().Matches(text) : Enumerable.Empty<Match>())
        {
            // A nick's address looks the same, but has the nick or "is" before it.
            if (!found.Any(l => match.Index >= l.Start && match.Index < l.Start + l.Length) && Uri.TryCreate("mailto:" + match.Value, UriKind.Absolute, out _))
            {
                found.Add(new Link(match.Index, match.Length, "mailto:" + match.Value, false));
            }
        }

        foreach (Match match in Channel().Matches(text))
        {
            if (rules.IsChannel(match.Value) && !found.Any(l => match.Index >= l.Start && match.Index < l.Start + l.Length))
            {
                found.Add(new Link(match.Index, match.Length, match.Value, true));
            }
        }

        found.Sort((a, b) => a.Start.CompareTo(b.Start));
        return found.ToImmutable();
    }

    /// <summary>Only these are ever opened. Anything else could start a program.</summary>
    public static bool IsSafe(string target) =>
        Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "ftp" or "mailto" or "irc" or "ircs" or "gemini";

    /// <summary>Leaves out the end of the sentence, but keeps a bracket that the address itself opened.</summary>
    private static int Trimmed(string address)
    {
        var length = address.Length;
        while (length > 0)
        {
            var last = address[length - 1];
            var opening = last switch
            {
                ')' => '(',
                ']' => '[',
                '}' => '{',
                '）' => '（',
                '】' => '【',
                '」' => '「',
                '』' => '『',
                '》' => '《',
                _ => '\0',
            };
            if (".,;:!?'\"*~>”’»›…、。，．；：！？".Contains(last, StringComparison.Ordinal)
                || (opening != '\0' && address.AsSpan(0, length).Count(last) > address.AsSpan(0, length).Count(opening)))
            {
                length--;
                continue;
            }

            break;
        }

        return length;
    }

    [GeneratedRegex(@"(?<![a-zÀ-ÖØ-öø-ɏḀ-ỿ\p{Nd}\p{Mn}\p{Pc}/])(?:(?:https?|ftp|ircs?|gemini)://|www\.(?=\w))(?:[^\s<>,\x00-\x1F]|,(?!https?://))+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Web();

    [GeneratedRegex(@"(?<![\w.!@/:=~+-])[\w][\w.+-]*@(?:[\w-]+\.)+\p{L}{2,}(?![\w@-])", RegexOptions.CultureInvariant)]
    private static partial Regex Mail();

    [GeneratedRegex(@"(?<![\w&/#])#[\w#][^\s,:.;!?()\[\]{}'""<>\x00-\x1F]*", RegexOptions.CultureInvariant)]
    private static partial Regex Channel();
}

/// <summary>Finishes a nick, channel or command that was begun.</summary>
public sealed class Completion
{
    private readonly IReadOnlyList<string> _choices;
    private readonly string _before;
    private readonly string _after;
    private readonly bool _isFirst;
    private bool _isWhole;
    private ChatApp _app = null!;
    private IReadOnlyList<string> _abouts = [];
    private int _at = -1;

    private Completion(IReadOnlyList<string> choices, string before, string after, bool isFirst) =>
        (_choices, _before, _after, _isFirst) = (choices, before, after, isFirst);

    /// <summary>How many choices there are to go through.</summary>
    public int Count => _choices.Count;

    /// <summary>The text after the latest choice.</summary>
    public string Text { get; private set; } = "";

    /// <summary>
    /// It was the only choice, and after it something else can be finished, such as the value of a
    /// setting. Another Tab begins with that.
    /// </summary>
    public bool HasNext => Count == 1 && !_isWhole;

    /// <summary>Where the caret goes.</summary>
    public int Caret { get; private set; }

    /// <summary>The latest choice, to say.</summary>
    public string Chosen { get; private set; } = "";

    /// <summary>What there is to choose from, best first.</summary>
    public IReadOnlyList<string> Choices => _choices;

    /// <summary>What a choice is, beside its text, or nothing.</summary>
    public string About(int index) => _abouts.Count > 0 ? _abouts[index]
        : _choices[index] is ['/', '^', .. var hushed] ? Commands.Find(_app, hushed)?.About ?? ""
        : _choices[index] is ['/', .. var command] ? Commands.Find(_app, command)?.About ?? ""
        : _choices[index] is ['$', .. var variable] ? _app?.AllVariables.FirstOrDefault(v => v.Name == variable)?.About ?? "" : "";

    /// <summary>A choice as it is spoken. Emoji go by their names.</summary>
    public string Spoken(int index) => _abouts.Count > 0 ? _abouts[index] : _choices[index];

    /// <summary>
    /// What to offer without being asked, while typing: for commands and what comes in them, and for
    /// words that start with @, # or a colon.
    /// </summary>
    public static Completion? Suggest(Conversation conversation, string text, int caret)
    {
        text = Commands.Meant(text, conversation.Network.App.Preferences);
        var start = StartOfWord(text, caret);
        var word = text[start..caret];
        var isCommand = text.StartsWith('/') && !text.StartsWith("//", StringComparison.Ordinal);
        return Commands.HasSecret(conversation.Network.App, conversation, text) ? null
            : (isCommand && word != "/^" && word.Length > (start == 0 ? 1 : 0)) || word is ['@' or '#', _, ..] || (word is [':', ..] && Emoji.NameAt(word, 0, word.Length) is not null)
            ? Start(conversation, text, caret) is { } found && !(found.Count == 1 && found._choices[0].Equals(word, StringComparison.OrdinalIgnoreCase)) ? found : null
            : null;
    }

    private static int StartOfWord(string text, int caret)
    {
        while (caret > 0 && !char.IsWhiteSpace(text[caret - 1]))
        {
            caret--;
        }

        return caret;
    }

    /// <summary>Goes straight to a choice.</summary>
    public void Choose(int index)
    {
        _at = index;
        Move(0);
    }

    /// <summary>Starts on the word before the caret, or gives null when nothing fits.</summary>
    public static Completion? Start(Conversation conversation, string text, int caret)
    {
        text = Commands.Meant(text, conversation.Network.App.Preferences);
        if (caret > 1 && text.StartsWith("/^", StringComparison.Ordinal))
        {
            // The ^ hides what comes of a command, and is no part of its name.
            var isName = StartOfWord(text, caret) == 0;
            return Start(conversation, "/" + text[2..], caret - 1) is not { } bare ? null
                : new Completion(isName ? [.. bare._choices.Select(c => "/^" + c.TrimStart('/'))] : bare._choices, isName ? "" : "/^" + bare._before[1..], bare._after, isFirst: false)
                { _app = bare._app, _abouts = bare._abouts, _isWhole = bare._isWhole };
        }

        var start = StartOfWord(text, caret);
        var word = text[start..caret];
        var network = conversation.Network;
        IEnumerable<string> choices;
        var isCommand = text.StartsWith('/') && !text.StartsWith("//", StringComparison.Ordinal);
        IReadOnlyList<string> Offer(IEnumerable<string> found, IEqualityComparer<string> names) =>
            network.IsHiddenFromScripts(conversation.Name) || Commands.HasSecret(network.App, conversation, text) ? [.. found.Distinct(names)]
                : network.App.Extensions.OnComplete(conversation, text[..start], word, [.. found.Distinct(names)]);
        if (start > 0 && isCommand && word.StartsWith('$'))
        {
            var variables = network.App.AllVariables.Select(v => "$" + v.Name).Where(v => v.StartsWith(word, StringComparison.OrdinalIgnoreCase)).ToList();
            return variables.Count == 0 ? null : new Completion(variables, text[..start], text[caret..], isFirst: false) { _app = network.App };
        }

        if (word.Length == 0 && isCommand && Topic(conversation, CommandCall.Words(text[1..caret])) is { Length: > 0 } topic)
        {
            return text[caret..].Trim().Length > 0 ? null
                : new Completion([topic], text[..caret], "", isFirst: false) { _app = network.App, _abouts = [Irc.Text.FormattedText.Strip(topic)], _isWhole = true };
        }

        if (start > 0 && isCommand && CommandCompletion.After(conversation, CommandCall.Words(text[1..start]), word) is { } next)
        {
            // Here an empty word is fine: Tab goes through all that can come.
            var all = Offer(next.Where(c => c.StartsWith(word, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase).Where(c => c.Length > 0).ToList();
            return all.Count == 0 ? null : new Completion(all, text[..start], text[caret..], isFirst: false) { _app = network.App };
        }

        if (word.Length == 0)
        {
            return null;
        }

        if (word[0] == ':' && Emoji.NameAt(word, 0, word.Length) is { } emoji)
        {
            var found = Emoji.Find(emoji).Take(20).ToList();
            return found.Count == 0 ? null
                : new Completion([.. found.Select(e => SkinTones.Apply(e.Text, network.App.Preferences.SkinTone))], text[..start], text[caret..], isFirst: false) { _app = network.App, _abouts = [.. found.Select(e => e.Name)] };
        }

        if (start == 0 && isCommand)
        {
            choices = Commands.Names(network.App).Select(c => "/" + c);
        }
        else if (network.Rules.IsChannel(word))
        {
            choices = network.Conversations.Where(c => c.Kind == ConversationKind.Channel).Select(c => c.Name);
        }
        else
        {
            // Whoever spoke last is the likeliest.
            word = word.TrimStart('@');
            start = caret - word.Length;
            var recent = conversation.Lines.Where(l => l.IsChat && !l.IsOwn).Reverse().Take(200).Select(l => l.Sender);
            var there = conversation.People.Select(p => p.Nick).ToHashSet(network.Names);
            if (conversation.Kind == ConversationKind.Channel)
            {
                choices = recent.Where(there.Contains).Concat(there.Order(StringComparer.OrdinalIgnoreCase));
                if (isCommand)
                {
                    choices = choices.Concat(People(conversation));
                }
            }
            else
            {
                choices = start > 0 && isCommand ? People(conversation) : [conversation.Name, network.Nick];
            }
        }

        var fitting = Offer(choices.Where(c => c.StartsWith(word, StringComparison.OrdinalIgnoreCase)), network.Names).Where(c => c.Length > 0).ToList();
        return word.Length == 0 || fitting.Count == 0 ? null
            : new Completion(fitting, text[..start], text[caret..], start == 0 && fitting[0][0] != '/' && !network.Rules.IsChannel(fitting[0])) { _app = network.App };
    }

    /// <summary>Other choices for a command: private chats, then whoever is in a channel with us.</summary>
    private static IEnumerable<string> People(Conversation here)
    {
        var all = here.Network.Conversations;
        return new[] { here }.Concat(all).Where(c => c.IsPrivate).Select(c => c.Nick)
            .Concat(all.Where(c => c.Kind == ConversationKind.Channel).SelectMany(c => c.People).Select(p => p.Nick).Order(StringComparer.OrdinalIgnoreCase))
            .Append(here.Network.Nick);
    }

    /// <summary>What /topic would change, to change only a part of it.</summary>
    private static string? Topic(Conversation here, string[] words)
    {
        var app = here.Network.App;
        var name = words.Length == 0 ? null : DefaultAliases.NamedBy(app.Settings, words[0]) ?? words[0];
        return name is null || Commands.Find(app, name)?.Name != "topic" ? null : words.Length switch
        {
            1 when here.Kind == ConversationKind.Channel => here.FormattedTopic,
            2 when here.Network.Rules.IsChannel(words[1]) => here.Network.Find(words[1])?.FormattedTopic,
            _ => null,
        };
    }

    /// <summary>Goes to the next choice, or the one before.</summary>
    public void Move(int step)
    {
        _at = _at < 0 && step < 0 ? _choices.Count - 1 : (_at + step + _choices.Count) % _choices.Count;
        var text = _choices[_at];
        Chosen = Spoken(_at);

        // After a folder or the first half of something, more comes at once.
        var word = text + (_isWhole ? "" : _isFirst ? (_app?.Preferences.NickSuffix ?? ":") + " " : text[^1] is '/' or '\\' or '=' or '+' ? "" : " ");
        Text = _before + word + (_after.StartsWith(' ') ? _after[1..] : _after);
        Caret = _before.Length + word.Length;
    }
}
