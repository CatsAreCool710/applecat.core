// AppleCat, an accessible IRC client for Windows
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

    private static bool IsNickLetter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '|' or '`';
}

/// <summary>A piece of text that is a link: a web address, or a channel to join.</summary>
public readonly record struct Link(int Start, int Length, string Target, bool IsChannel);

/// <summary>Finds links in plain text.</summary>
public static partial class Links
{
    /// <summary>Puts "link", or which site it goes to, where a link is.</summary>
    internal static string Shorten(string text, bool keepsSite) => Web().Replace(text, match =>
    {
        var length = Trimmed(match.Value);
        var target = match.Value[..length];
        var site = keepsSite && Uri.TryCreate(target.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + target : target, UriKind.Absolute, out var uri)
            ? " to " + (uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host) : "";
        return $"link{site}{match.Value[length..]}";
    });

    public static ImmutableArray<Link> Find(string text, ServerRules rules)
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
            var isClosing = last is ')' or ']' or '}';
            var opening = last switch { ')' => '(', ']' => '[', _ => '{' };
            if (".,;:!?'\"*_~>".Contains(last, StringComparison.Ordinal)
                || (isClosing && address.AsSpan(0, length).Count(last) > address.AsSpan(0, length).Count(opening)))
            {
                length--;
                continue;
            }

            break;
        }

        return length;
    }

    [GeneratedRegex(@"(?<![\w/])(?:(?:https?|ftp|ircs?|gemini)://|www\.(?=\w))[^\s<>\x00-\x1F]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Web();

    [GeneratedRegex(@"(?<![\w&/#])#[\w#][^\s,:.;!?()\[\]{}'""<>\x00-\x1F]*", RegexOptions.CultureInvariant)]
    private static partial Regex Channel();
}

/// <summary>What an irc: or ircs: link asks for.</summary>
public sealed record IrcLink(string Host, int Port, bool UseTls, string? Channel, string? Key)
{
    public static IrcLink? Parse(string text)
    {
        // Channels often come with their # as it is, which a web address would end at.
        var hash = text.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            text = text[..hash] + "%23" + text[(hash + 1)..].Replace("#", "%23", StringComparison.Ordinal);
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("irc" or "ircs") || uri.Host.Length == 0)
        {
            return null;
        }

        // An irc: link may be old. Encryption is tried unless it names the port that never has it.
        var useTls = uri.Scheme == "ircs" || uri.Port is -1 or 6697;
        var channel = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')).Split(',')[0];
        if (channel.AsSpan().ContainsAny("\r\n\0 "))
        {
            return null;
        }

        var key = Uri.UnescapeDataString(uri.Query.TrimStart('?'));
        return new IrcLink(
            uri.Host, uri.Port == -1 ? 6697 : uri.Port, useTls,
            channel.Length == 0 ? null : channel[0] is '#' or '&' or '+' or '!' ? channel : "#" + channel,
            key.Length == 0 || key.AsSpan().ContainsAny("\r\n\0 ") ? null : key);
    }
}

/// <summary>Finishes a nick, channel or command that was begun.</summary>
public sealed class Completion
{
    private readonly IReadOnlyList<string> _choices;
    private readonly string _before;
    private readonly string _after;
    private readonly bool _isFirst;
    private int _at = -1;

    private Completion(IReadOnlyList<string> choices, string before, string after, bool isFirst) =>
        (_choices, _before, _after, _isFirst) = (choices, before, after, isFirst);

    /// <summary>How many choices there are to go through.</summary>
    public int Count => _choices.Count;

    /// <summary>The text after the latest choice.</summary>
    public string Text { get; private set; } = "";

    /// <summary>Where the caret goes.</summary>
    public int Caret { get; private set; }

    /// <summary>The latest choice, to say.</summary>
    public string Chosen { get; private set; } = "";

    /// <summary>Starts on the word before the caret, or gives null when nothing fits.</summary>
    public static Completion? Start(Conversation conversation, string text, int caret)
    {
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        var word = text[start..caret];
        var network = conversation.Network;
        IEnumerable<string> choices;
        var isCommand = text.StartsWith('/') && !text.StartsWith("//", StringComparison.Ordinal);
        IReadOnlyList<string> Offer(IEnumerable<string> found, IEqualityComparer<string> names) =>
            network.App.HidesFromScripts && (conversation.IsEncrypted || Commands.HasSecret(network.App, conversation, text)) ? [.. found.Distinct(names)]
                : network.App.Extensions.OnComplete(conversation, text[..start], word, [.. found.Distinct(names)]);
        if (start > 0 && isCommand && CommandCompletion.After(conversation, CommandCall.Words(text[1..start]), word) is { } next)
        {
            // Here an empty word is fine: Tab goes through all that can come.
            var all = Offer(next.Where(c => c.StartsWith(word, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase).Where(c => c.Length > 0).ToList();
            return all.Count == 0 ? null : new Completion(all, text[..start], text[caret..], isFirst: false);
        }

        if (word.Length == 0)
        {
            return null;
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
            choices = conversation.Kind == ConversationKind.Channel
                ? recent.Where(there.Contains).Concat(there.Order(StringComparer.OrdinalIgnoreCase))
                : [conversation.Name, network.Nick];
        }

        var fitting = Offer(choices.Where(c => c.StartsWith(word, StringComparison.OrdinalIgnoreCase)), network.Names).Where(c => c.Length > 0).ToList();
        return word.Length == 0 || fitting.Count == 0 ? null
            : new Completion(fitting, text[..start], text[caret..], start == 0 && fitting[0][0] != '/' && !network.Rules.IsChannel(fitting[0]));
    }

    /// <summary>Goes to the next choice, or the one before.</summary>
    public void Move(int step)
    {
        _at = _at < 0 && step < 0 ? _choices.Count - 1 : (_at + step + _choices.Count) % _choices.Count;
        Chosen = _choices[_at];

        // After a folder or the first half of something, more comes at once.
        var word = Chosen + (_isFirst ? ": " : Chosen[^1] is '/' or '\\' or '=' or '+' ? "" : " ");
        Text = _before + word + (_after.StartsWith(' ') ? _after[1..] : _after);
        Caret = _before.Length + word.Length;
    }
}
