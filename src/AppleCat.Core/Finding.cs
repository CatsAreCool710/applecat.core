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
    /// <summary>The newest messages that mention the user, newest first.</summary>
    public async Task<ImmutableArray<FoundLine>> MentionsAsync(int most = 500)
    {
        var kept = await app.History.MentionsAsync(most);
        return Together(kept, null, l => l is { IsMention: true, IsOwn: false }, most);
    }

    /// <summary>The newest links, newest first: of one conversation, or of all.</summary>
    public async Task<ImmutableArray<FoundLink>> LinksAsync(Conversation? where = null, int most = 500)
    {
        var kept = where is { IsTalk: false } ? [] : await app.History.WithLinksAsync(where?.Network.Config.Id, where?.Network.HistoryKey(where.Name), most);
        var links = ImmutableArray.CreateBuilder<FoundLink>();
        foreach (var message in Together(kept, where, l => l.Text.Contains("://", StringComparison.Ordinal) || l.Text.Contains("www.", StringComparison.OrdinalIgnoreCase), most))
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
    /// of one person or everyone. What a bouncer keeps can be asked for too. Each comes once.
    /// </summary>
    public async Task<ImmutableArray<FoundLine>> SearchAsync(string text, ChatNetwork? network, string? conversation, string? sender, bool asksBouncer, int most = 500)
    {
        ArgumentNullException.ThrowIfNull(text);
        var here = await app.History.SearchAsync(text, network?.Config.Id, conversation is null ? null : network?.HistoryKey(conversation), sender, most);
        if (!asksBouncer || text.Trim().Length == 0)
        {
            return here;
        }

        var known = here.Select(KeyOf).ToHashSet();
        var all = here.ToList();
        foreach (var asked in app.Networks.Where(n => n.CanSearch && (network is null || n == network)).ToList())
        {
            all.AddRange((await asked.SearchBouncerAsync(text.Trim(), conversation, sender) ?? []).Where(f => known.Add(KeyOf(f))));
        }

        return [.. all.OrderByDescending(f => f.Line.Time)];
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

        var wanted = WordsOf(here, search.Text);
        bool Fits(ChatLine l) => search.Text.Length == 0 ? l is { IsChat: true, IsDeleted: false, IsMention: true } : wanted.Fits(l);
        bool FitsStored(StoredLine l) => l.Kind <= LineKind.Notice && !l.IsDeleted && (search.Text.Length == 0 ? l.IsMention : wanted.Has(l.Sender, FormattedText.Strip(l.Text)));
        Mark(here);
        var from = search.At is { } at && here.Lines.IndexOf(at) is >= 0 and var i ? i : here.Lines.Count;
        while (true)
        {
            for (i = from + (isNewer ? 1 : -1); i >= 0 && i < here.Lines.Count; i += isNewer ? 1 : -1)
            {
                if (Fits(here.Lines[i]))
                {
                    here.Search = (search.Text, here.Lines[i]);
                    app.GoToLine(here, here.Lines[i]);
                    return null;
                }
            }

            if (isNewer)
            {
                return "No newer one";
            }

            // Past the oldest line that is in, the history goes on. Only what leads to a match is taken in.
            var oldest = here.Lines.FirstOrDefault(l => !l.IsSeparator);
            if (!here.IsTalk || !await here.Network.LoadToStoredAsync(here, FitsStored))
            {
                here.Search = (search.Text, null);
                return from < here.Lines.Count ? "No older one. The next starts at the newest" : "Not found";
            }

            from = oldest is null ? here.Lines.Count : Math.Max(0, here.Lines.IndexOf(oldest));
        }
    }

    /// <summary>Whose messages are looked for, as in "from:ann dinner", and the words in them.</summary>
    private static (string Sender, string Words) FromWhom(string text)
    {
        const string From = "from:";
        return text.StartsWith(From, StringComparison.OrdinalIgnoreCase) && CommandCall.Split(text[From.Length..]) is { First.Length: > 0 } parts ? parts : ("", text);
    }

    /// <summary>Goes to the next message of the person who sent this one.</summary>
    public Task<string?> SamePersonAsync(Conversation here, ChatLine line, bool isNewer)
    {
        ArgumentNullException.ThrowIfNull(line);
        Start(here, "from:" + line.Sender, line);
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
        here.Found = words is not null && here.Search?.At is { } at && !words.Fits(at) ? words with { Line = at } : words;
    }

    /// <summary>How many of the messages that are open here have what is searched for.</summary>
    public static int Count(Conversation here)
    {
        ArgumentNullException.ThrowIfNull(here);
        return here.Search is not { } search ? 0
            : search.Text.Length == 0 ? here.Lines.Count(l => l is { IsChat: true, IsDeleted: false, IsMention: true })
            : WordsOf(here, search.Text) is var words ? here.Lines.Count(words.Fits) : 0;
    }

    private static FoundWords WordsOf(Conversation here, string text)
    {
        var (sender, words) = FromWhom(text);
        return new(sender, words, here.Network.Names);
    }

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
