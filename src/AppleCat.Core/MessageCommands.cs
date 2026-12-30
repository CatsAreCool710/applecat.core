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
using System.Globalization;

namespace AppleCat.Core;

/// <summary>The commands for single messages, which are known by how many back they are: 1 is the newest.</summary>
public static partial class Commands
{
    private static readonly ImmutableDictionary<string, bool> CopyOptions =
        ImmutableDictionary<string, bool>.Empty.Add("words", false).Add("time", false).Add("nick", false).Add("last", true);

    private static ImmutableArray<Command> MessageCommands() =>
    [
        new("picture", "[-hide] [NUMBER]", "Shows the picture of the last link in a window, or of the link in the message that many back. -hide takes a picture out of the messages", Picture),
        new("copy", "[-words, -time or -nick] [-last COUNT] [NUMBER]", "Copies the last message, or the one that many back: only the words, with its time, or only the nick. With -last, that many messages up to it", Copy),
        new("resend", "[NUMBER]", "Sends the newest message of yours again that didn't go out, or the one that many back", Resend),
        new("unfold", "[NUMBER]", "Shows each of the newest joins, parts and quits here that are in one line, or all of the newest long message. With a number, those of the message that many back", Unfold),
        new("mentions", "[goto NUMBER]", "Lists the latest mentions of you with their numbers, or goes to one", Mentioned),
        new("urls", "[COUNT]", "Lists the newest links here, with the numbers that /url takes", c =>
        {
            var most = 10;
            if (c.Rest.Length > 0 && (!int.TryParse(c.Rest, NumberStyles.None, CultureInfo.InvariantCulture, out most) || most < 1))
            {
                return Usage(c, "urls");
            }

            var links = LinksIn(c.Conversation).Reverse().Take(most).Index().Reverse().ToList();
            foreach (var (index, (_, line, link)) in links)
            {
                Show(c, $"{index + 1}. {line.Sender}: {link}", line.IsSecret);
            }

            return Answer(c, links.Count == 0 ? "No links here" : $"{Wording.Count(links.Count, "link", "links")} listed");
        }),
        new("gsearch", "[-nick NICK] [-network NAME] [-channel NAME] [-server] WORDS",
            "Lists the messages with these words from every buffer, oldest first, or only some of them. With -server, what your bouncer keeps too", SearchAll),
    ];

    /// <summary>A number from 1 on, or null.</summary>
    private static int? NumberIn(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    /// <summary>The links of a conversation, the newest last.</summary>
    private static IEnumerable<(Conversation Where, ChatLine Line, string Link)> LinksIn(Conversation where) => where.Lines
        .Where(l => l is { IsChat: true, IsDeleted: false })
        .SelectMany(l => where.Network.App.LinksOf(l, where.Network.Rules).Select(k => (where, l, k.Target)))
        .Where(l => !where.Network.Rules.IsChannel(l.Target));

    private static Task<bool> GoTo(CommandCall c, (Conversation Where, ChatLine Line)? place, string otherwise)
    {
        if (place is not var (where, line))
        {
            return Problem(c, otherwise);
        }

        c.App.GoToLine(where, line);
        return Yes;
    }

    private static async Task<bool> Picture(CommandCall c)
    {
        var (first, after) = CommandCall.Split(c.Rest);
        var isHidden = first.Equals("-hide", StringComparison.OrdinalIgnoreCase);
        var rest = isHidden ? after : c.Rest;
        var number = NumberIn(rest);
        if (rest.Length > 0 && number is null)
        {
            return await Usage(c, "picture");
        }

        var line = number is { } back ? RecentMessages.At(c.Conversation, back)
            : c.Conversation.Buffer.Lines.LastOrDefault(l => l is { IsDeleted: false } && (l.Preview is { Image.IsEmpty: false } || (!isHidden && LinkPreviews.LinkIn(l) is not null)));
        if (line is null || (isHidden && line.Preview is not { Image.IsEmpty: false }))
        {
            return await Problem(c, number is not null && line is null ? $"There is no message {number}" : isHidden ? "There is no picture to hide" : "There is no link here");
        }

        if (isHidden)
        {
            LinkPreviews.Hide(line);
            return await Answer(c, "Picture hidden");
        }

        return await c.App.ShowPictureAsync(ChatApp.HomeOf(c.Conversation, line), line) is not { } problem || await Problem(c, problem);
    }

    private static Task<bool> Copy(CommandCall c)
    {
        var typed = CommandOptions.Read(c.Rest, CopyOptions);
        var count = typed.Has("last") ? NumberIn(typed["last"]) : 1;
        var number = typed.Words.Count == 0 ? 1 : NumberIn(Given(typed));
        if (typed.Problem is { } wrong)
        {
            return Problem(c, wrong);
        }

        if (count is not { } many || number is not { } back || typed.Given.Count(g => g != "last") > 1)
        {
            return Usage(c, "copy");
        }

        // Up to the one with the number, as they were said.
        var lines = c.Conversation.Buffer.Lines.Where(l => !l.IsSeparator).Reverse().Skip(back - 1).Take(many).Reverse().ToList();
        List<string> texts = [.. lines.Select(l => typed.Has("nick") ? (l.IsChat ? l.Sender : "")
            : typed.Has("words") ? c.App.Wording.Copied(l, Wording.CopyFormats[1].Format)
            : typed.Has("time") ? c.App.Wording.Copied(l, Wording.CopyFormats[2].Format)
            : c.App.Wording.Copied(l)).Where(t => t.Length > 0)];
        return texts.Count > 0 ? Ask(c.With(string.Join(Environment.NewLine, texts)), WindowRequest.Copy)
            : Problem(c, lines.Count > 0 && typed.Has("nick") ? "Nobody said that" : "No message");
    }

    private static async Task<bool> Resend(CommandCall c)
    {
        var number = NumberIn(c.Rest);
        if (c.Rest.Length > 0 && number is null)
        {
            return await Usage(c, "resend");
        }

        // One that went out since, because it was sent again, isn't sent a third time.
        var lines = c.Conversation.Buffer.Lines;
        var line = number is { } back ? RecentMessages.At(c.Conversation, back)
            : lines.Reverse().FirstOrDefault(l => ChatApp.CanSendAgain(l)
                && !lines.Skip(lines.IndexOf(l) + 1).Any(o => o is { IsOwn: true, SendState: SendState.Done or SendState.Sending } && o.Kind == l.Kind && o.Text == l.Text));
        return line is null ? await Problem(c, number is null ? "Every message of yours here was sent" : $"There is no message {number}")
            : !ChatApp.CanSendAgain(line) ? await Problem(c, line.IsOwn ? $"Message {number} was sent" : $"Message {number} isn't yours")
            : await ChatApp.SendAgainAsync(c.Conversation, line);
    }

    private static Task<bool> Unfold(CommandCall c)
    {
        var number = NumberIn(c.Rest);
        if (c.Rest.Length > 0 && number is null)
        {
            return Usage(c, "unfold");
        }

        var line = number is { } back ? RecentMessages.At(c.Conversation, back) : c.Conversation.Buffer.Lines.LastOrDefault(l => !l.Group.IsEmpty || l.IsFolded);
        switch (line)
        {
            case { IsFolded: true }:
                line.Unfold();
                return Answer(c, line.Listed);
            case { Group.IsEmpty: false }:
                return Answer(c, $"{c.Conversation.ShowEach(line)} lines");
            default:
                return Problem(c, number is null ? "Nothing here is in a group or folded" : line is null ? $"There is no message {number}" : $"Message {number} isn't a group or folded");
        }
    }

    /// <summary>The same mentions as in their window: those that are kept, and those that are only open.</summary>
    private static async Task<bool> Mentioned(CommandCall c)
    {
        var (word, rest) = CommandCall.Split(c.Rest);
        var isGoing = word.Equals("goto", StringComparison.OrdinalIgnoreCase) && NumberIn(rest) is not null;
        if (word.Length > 0 && !isGoing)
        {
            return await Usage(c, "mentions");
        }

        var all = await c.App.Finding.MentionsAsync();
        if (isGoing)
        {
            var wanted = NumberIn(rest)!.Value;
            if (all.ElementAtOrDefault(wanted - 1) is not { } found)
            {
                return await Problem(c, $"There is no mention {wanted}");
            }

            if (await c.App.OpenAsync(found, c.Asked) is not { } opened)
            {
                return await Problem(c, "That message isn't in the history any more");
            }

            if (opened.Went)
            {
                c.App.GoToLine(opened.Where, opened.Line);
            }

            return true;
        }

        var shown = all.Take(20).ToList();
        foreach (var (index, one) in shown.Index().Reverse())
        {
            // Two networks can both have a #cats.
            var network = c.App.Networks.FirstOrDefault(n => n.Config.Id == one.NetworkId);
            var where = network?.Find(one.Conversation);
            var isElsewhere = shown.Exists(o => o.NetworkId != one.NetworkId && o.Conversation.Equals(one.Conversation, StringComparison.OrdinalIgnoreCase));
            var line = one.Line.MessageId is { } id ? where?.Find(id) : where?.Lines.LastOrDefault(l => l.Time == one.Line.Time && l.Sender == one.Line.Sender && l.Text == one.Line.Text);
            Show(c, $"{index + 1}. {(isElsewhere && network is not null ? network.Title + " " : "")}{where?.Title ?? one.Conversation}: {line?.Listed ?? TextLog.Write(one.Line)}",
                line?.IsSecret ?? one.Line.Secrecy != Secrecy.None);
        }

        return await Answer(c, shown.Count == 0 ? "No mentions" : Listed(c, Wording.Count(shown.Count, "mention", "mentions")));
    }

    private static async Task<bool> SearchAll(CommandCall c)
    {
        var rest = c.Rest;
        string? nick = null, channel = null;
        ChatNetwork? network = null;
        var asksServer = false;
        for (var isOption = true; isOption;)
        {
            var (option, after) = CommandCall.Split(rest);
            switch (option.ToUpperInvariant())
            {
                case "-NICK" when after.Length > 0:
                    (nick, rest) = TakeValue(after);
                    break;
                case "-CHANNEL" when after.Length > 0:
                    (channel, rest) = TakeValue(after);
                    break;
                case "-NETWORK" when after.Length > 0:
                    (var name, rest) = TakeValue(after);
                    if (NamedNetwork(c.App, name) is not { } found)
                    {
                        return await Problem(c, $"There is no network {name}");
                    }

                    network = found;
                    break;
                case "-SERVER":
                    (asksServer, rest) = (true, after);
                    break;
                default:
                    // Other words can begin like that too.
                    isOption = false;
                    break;
            }
        }

        if (rest.Length == 0 && (channel is null || asksServer))
        {
            return await Usage(c, "gsearch");
        }

        network ??= channel is null ? null : c.Network;
        if (asksServer && !c.App.Finding.CanAskBouncer(network))
        {
            return await Problem(c, "This bouncer can't search");
        }

        if (c.App.Finding.Read(rest).Problem is { } wrong)
        {
            return await Problem(c, wrong);
        }

        var all = await c.App.Finding.SearchAsync(rest, network, channel, nick, asksServer, 100);
        foreach (var one in all.Take(100).Reverse())
        {
            var title = c.App.Networks.FirstOrDefault(n => n.Config.Id == one.NetworkId)?.Title;
            Show(c, $"{(title is null ? "" : title + " ")}{one.Conversation}: {TextLog.Write(one.Line)}", one.Line.Secrecy != Secrecy.None);
        }

        return await Answer(c, all.IsEmpty ? "Nothing found" : Listed(c, (all.Length >= 100 ? "The newest " : "") + Wording.Count(Math.Min(all.Length, 100), "message", "messages")));
    }
}
