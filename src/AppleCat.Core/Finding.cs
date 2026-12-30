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
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>A link that someone sent, and the message it is in.</summary>
public sealed record FoundLink(FoundLine Message, string Target);

/// <summary>Mentions and links from every conversation: those that are kept, and those that are only open.</summary>
public sealed class Finding(ChatApp app)
{
    /// <summary>
    /// Reads what was typed to search for, with the networks that there are. When it has a
    /// <see cref="SearchWords.Problem"/>, that is to be told, as nothing will be found.
    /// </summary>
    public SearchWords Read(string text)
    {
        var words = SearchWords.Read(text, app.Clock.GetUtcNow());
        if (words.Buffers.IsEmpty && words.Networks.IsEmpty)
        {
            return words;
        }

        // The history asks on another thread, so it gets what is so now.
        bool IsRemoved(string name) => name.Equals(Commands.RemovedNetworks, StringComparison.OrdinalIgnoreCase);
        var all = app.Networks.Select(n => (n.Config.Id, n.Title, n.Rules.CaseMapping)).ToList();
        if (words.Networks.FirstOrDefault(name => !IsRemoved(name) && !all.Exists(n => n.Title.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } unknown)
        {
            return words with { Problem = words.Problem ?? $"There is no network {unknown}" };
        }

        return words with
        {
            Takes = (id, name) =>
            {
                var (_, title, mapping) = all.Find(n => n.Id == id);
                return (words.Networks.IsEmpty || words.Networks.Any(n => title is null ? IsRemoved(n) : title.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    && (words.Buffers.IsEmpty || words.Buffers.Any(b => mapping is null ? name.Equals(b, StringComparison.OrdinalIgnoreCase) : name == mapping.Fold(b)));
            },
        };
    }

    /// <summary>The newest messages that mention the user, newest first.</summary>
    public async Task<ImmutableArray<FoundLine>> MentionsAsync(int most = 500)
    {
        var kept = await app.History.MentionsAsync(most);
        return Together(kept, null, l => l is { IsMention: true, IsOwn: false }, most);
    }

    /// <summary>The newest links, newest first: of one conversation, or of all.</summary>
    public async Task<ImmutableArray<FoundLink>> LinksAsync(Conversation? where = null, int most = 500)
    {
        var kept = where is { IsTalk: false } ? [] : await app.History.SearchAsync(new SearchWords { HasLink = true }, where?.Network.Config.Id, where?.Network.HistoryKey(where.Name), null, most);
        var links = ImmutableArray.CreateBuilder<FoundLink>();
        foreach (var message in Together(kept, where, l => SearchWords.CanHaveLink(l.Text), most))
        {
            var rules = app.Networks.FirstOrDefault(n => n.Config.Id == message.NetworkId)?.Rules ?? Irc.Protocol.ServerRules.Default;
            links.AddRange(Links.Find(Irc.Text.FormattedText.Strip(message.Line.Text), rules)
                .Where(l => !rules.IsChannel(l.Target)).Select(l => l.Target).Distinct().Reverse().Select(l => new FoundLink(message, l)));
        }

        return [.. links.Take(most)];
    }

    /// <summary>Whether the bouncer of a network can search, or that of any network for null.</summary>
    public bool CanAskBouncer(ChatNetwork? network) => app.Networks.Any(n => n.CanSearch && (network is null || n == network));

    /// <summary>
    /// The messages with some words, newest first: of one conversation, of a network, or of all, and
    /// of one person or everyone. What a bouncer keeps can be asked for too. Each comes once. What
    /// can't be read, such as a wrong date, is told to the user, and nothing is found.
    /// </summary>
    public async Task<ImmutableArray<FoundLine>> SearchAsync(string text, ChatNetwork? network, string? conversation, string? sender, bool asksBouncer, int most = 500)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = Read(text);
        if (words.Problem is { } problem)
        {
            _ = TellAsync(problem);
            return [];
        }

        var here = await app.History.SearchAsync(words, network?.Config.Id, conversation is null ? null : network?.HistoryKey(conversation), sender, most);
        if (!asksBouncer || words.AllWords.Length == 0)
        {
            return here;
        }

        var known = here.Select(KeyOf).ToHashSet();
        var all = here.ToList();
        foreach (var asked in app.Networks.Where(n => n.CanSearch && (network is null || n == network)
            && (words.Networks.IsEmpty || words.Networks.Contains(n.Title, StringComparer.OrdinalIgnoreCase))).ToList())
        {
            foreach (var where in conversation is not null || words.Buffers.IsEmpty ? [conversation] : words.Buffers.Cast<string?>())
            {
                all.AddRange((await asked.SearchBouncerAsync(words, where, sender) ?? []).Where(f => known.Add(KeyOf(f))));
            }
        }

        return [.. all.OrderByDescending(f => f.Line.Time)];
    }

    /// <summary>A window says how many it found as soon as it knows. This comes after that, or nobody would hear it.</summary>
    private async Task TellAsync(string problem)
    {
        await Task.Yield();
        app.Announcer.Answer(problem);
    }

    /// <summary>What makes it another message: the same can be said in two channels at once.</summary>
    private static object KeyOf(FoundLine f) => f.Line.MessageId is { } id ? (f.NetworkId, f.Conversation, id)
        : (f.NetworkId, f.Conversation, f.Line.Time.ToUnixTimeMilliseconds(), f.Line.Kind, f.Line.Sender, f.Line.Text);

    /// <summary>What is open isn't all kept: the history can be off, for all or for one.</summary>
    private ImmutableArray<FoundLine> Together(ImmutableArray<FoundLine> kept, Conversation? where, Func<ChatLine, bool> fits, int most)
    {
        var known = kept.Select(KeyOf).ToHashSet();
        var open = app.AllConversations.Where(c => where is null ? c.Kind != ConversationKind.Window : c == where)
            .SelectMany(c => c.Lines.Where(l => l is { IsChat: true, IsDeleted: false } && fits(l))
                .Select(l => new FoundLine(c.Network.Config.Id, c.Network.HistoryKey(c.Name), StoredLine.Of(l))))
            .Where(f => known.Add(KeyOf(f)));
        return [.. kept.Concat(open).OrderByDescending(f => f.Line.Time).Take(most)];
    }

    /// <summary>
    /// Goes to the next older or newer message with the text that was last looked for in a
    /// conversation. Returns what to tell the user when there is none.
    /// </summary>
    public async Task<string?> AgainAsync(Conversation here, bool isNewer = false)
    {
        ArgumentNullException.ThrowIfNull(here);
        if (here.Search is not { } search)
        {
            return "Nothing to find. Type /find with some words first";
        }

        var words = Read(search.Text);
        if ((words.Problem ?? (words.Takes?.Invoke(here.Network.Config.Id, here.Network.HistoryKey(here.Name)) == false ? Elsewhere : null)) is { } problem)
        {
            // Going on asks for other words, instead of telling the same each time.
            Stop(here);
            return problem;
        }

        var asked = app.CommandNow?.Asked ?? app.Ask();
        var wanted = new FoundWords(words, here.Network.Names);
        bool Fits(ChatLine l) => search.Text.Length == 0 ? l is { IsChat: true, IsDeleted: false, IsMention: true } : wanted.Fits(l);
        bool FitsStored(StoredLine l) => l.Kind <= LineKind.Notice && !l.IsDeleted && (search.Text.Length == 0 ? l.IsMention : wanted.Has(l.Sender, FormattedText.Strip(l.Text), l.Time, l.IsMention));
        Mark(here);
        var from = search.At is { } at && here.Lines.IndexOf(at) is >= 0 and var i ? i : here.Lines.Count;
        while (true)
        {
            for (i = from + (isNewer ? 1 : -1); i >= 0 && i < here.Lines.Count; i += isNewer ? 1 : -1)
            {
                if (Fits(here.Lines[i]))
                {
                    here.Search = (search.Text, here.Lines[i]);
                    app.GoToLine(here, here.Lines[i], asked);
                    return null;
                }
            }

            if (isNewer)
            {
                return "No newer one";
            }

            // Past the oldest line that is in, the history goes on. Only what leads to a match is taken in.
            var oldest = here.Lines.FirstOrDefault(l => !l.IsSeparator);
            var found = here.IsTalk ? await here.Network.LoadToStoredAsync(here, FitsStored, words.Since, words.Until) : false;
            if (found is null)
            {
                return "Older messages can't be read";
            }

            if (!found.Value)
            {
                here.Search = (search.Text, null);
                return from < here.Lines.Count ? "No older one. The next starts at the newest" : "Not found";
            }

            from = oldest is null ? here.Lines.Count : Math.Max(0, here.Lines.IndexOf(oldest));
        }
    }

    /// <summary>What to tell when only another conversation is looked for in one.</summary>
    internal const string Elsewhere = "That is about another buffer. /search looks in all of them";

    /// <summary>Goes to the next message of the person who sent this one.</summary>
    public Task<string?> SamePersonAsync(Conversation here, ChatLine line, bool isNewer)
    {
        ArgumentNullException.ThrowIfNull(line);
        Start(here, "from:" + CommandOptions.Quoted(line.Sender), line);
        return AgainAsync(here, isNewer);
    }

    /// <summary>What is looked for in a conversation, and the message that it goes on from.</summary>
    public static void Start(Conversation here, string text, ChatLine? at = null)
    {
        ArgumentNullException.ThrowIfNull(here);
        here.Search = (text, at);
        Mark(here);
    }

    /// <summary>Ends the search in a conversation: nothing is marked any more, and there is no next one. False when there was none.</summary>
    public static bool Stop(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        var hadAny = here.Search is not null;
        here.Search = null;
        Unmark(here);
        return hadAny;
    }

    /// <summary>What was found is no longer marked. The search can still go on, and marks it again.</summary>
    public static void Unmark(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        here.Found = null;
    }

    private static void Mark(Conversation here)
    {
        // Mentions, which nothing alone stands for, are marked already.
        var words = here.Search is { Text.Length: > 0 } search ? WordsOf(here, search.Text) : null;

        // The search window finds words in any order. Going on from there takes them as they are.
        here.Found = words?.Search.Problem is not null ? null : words is not null && here.Search?.At is { } at && !words.Fits(at) ? words with { Line = at } : words;
    }

    /// <summary>How many of the messages that are open here have what is searched for.</summary>
    public static int Count(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        return here.Search is not { } search ? 0
            : search.Text.Length == 0 ? here.Lines.Count(l => l is { IsChat: true, IsDeleted: false, IsMention: true })
            : here.Lines.Count(WordsOf(here, search.Text).Fits);
    }

    private static FoundWords WordsOf(Conversation here, string text) => new(here.Network.App.Finding.Read(text), here.Network.Names);

    /// <summary>True once something was looked for, so that there is a next one.</summary>
    public static bool HasStarted(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        return here.Search is not null;
    }

    /// <summary>Goes to the first message that wasn't read when the conversation was opened. False when there is none.</summary>
    public bool GoToFirstUnread(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        if (here.Buffer.FirstUnread is not { } first || !here.Buffer.Lines.Contains(first))
        {
            return false;
        }

        app.GoToLine(here, first);
        return true;
    }
}
