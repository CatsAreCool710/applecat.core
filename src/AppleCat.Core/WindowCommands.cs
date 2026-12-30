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

using System.Globalization;

namespace AppleCat.Core;

/// <summary>The commands for windows.</summary>
public static partial class Commands
{
    private static Task<bool> Window(CommandCall c)
    {
        var app = c.App;
        var here = c.Conversation.Buffer;
        var (what, rest) = CommandCall.Split(c.Rest);
        if (int.TryParse(what, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return GoTo(c, app.Numbered.ElementAtOrDefault(number - 1), $"There is no buffer {number}");
        }

        if (Needs.WhyNot(app, "buffer", what) is { } notHere)
        {
            return Problem(c, notHere);
        }

        switch (what.ToUpperInvariant())
        {
            case "" or "LIST":
                foreach (var (index, window) in app.Numbered.Index().Where(w => w.Item is not null))
                {
                    Show(c, $"{index + 1}. {window!.Spoken}{(window.Kind == ConversationKind.Server ? "" : $", {NetworkOf(window)}")}, {LevelText.Write(window.Levels)}");
                }

                return Answer(c, Listed(c, Wording.Count(c.Listed.Count, "buffer", "buffers")));
            case "NEW":
                return New(c, rest);
            case "CLOSE":
                if (CommandCall.Words(rest) is { Length: 1 or 2 } ends && Array.TrueForAll(ends, e => int.TryParse(e, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                {
                    return CloseRange(c, int.Parse(ends[0], CultureInfo.InvariantCulture), int.Parse(ends[^1], CultureInfo.InvariantCulture));
                }

                if (here.IsProtected)
                {
                    return Problem(c, Wording.Protected(here));
                }

                if (here.IsStatus)
                {
                    return app.CloseStatus(here) ? Answer(c, "The Status window is closed. /buffer status opens it") : Problem(c, "It is the only buffer there is");
                }

                if (here.Window is not null)
                {
                    var had = here.Parts.Select(p => p.TalkName).ToList();
                    app.CloseWindow(here);
                    return Answer(c, $"{here.Name} closed{(had.Count == 0 ? "" : $". {Wording.Names(had)} {(had.Count == 1 ? "has its" : "have their")} own place in the list again")}");
                }

                _ = here.Network.CloseAsync(here, rest.Trim());
                return Yes;
            case "STATUS":
                return Status(c, rest.Trim());
            case "PROTECT" or "IMMORTAL":
                if (rest.Trim().ToUpperInvariant() is var wish && wish is not ("" or "ON" or "OFF"))
                {
                    return Problem(c, "/buffer protect is on or off");
                }

                if (wish.Length > 0)
                {
                    here.IsProtected = wish == "ON";
                    if (wish == "OFF")
                    {
                        app.CloseWhenEmpty(here);
                    }
                }

                return Answer(c, here.IsProtected ? $"{here.Title} is protected from being closed" : $"{here.Title} isn't protected from being closed");
            case "ITEM":
                return Item(c, here, rest);
            case "ADD":
                return AddParts(c, here, rest);
            case "REMOVE":
                return RemovePart(c, here, rest.Trim());
            case "TALK":
                return PartOf(c, here, rest.Trim(), next: true) is not { } wantedPart ? Problem(c, here.Parts.Count == 0 ? NoParts : $"{here.Name} doesn't have {rest.Trim()}")
                    : TalkTo(c, wantedPart);
            case "NEXT_CHANNEL" or "PREVIOUS_CHANNEL" or "PREV_CHANNEL":
                return app.NeighborPart(what.StartsWith('n') || what.StartsWith('N') ? 1 : -1) is { } neighbor ? TalkTo(c, neighbor)
                    : Problem(c, here.Parts.Count == 1 ? $"{here.Parts[0].Title} is the only one in {here.Name}" : NoParts);
            case "NAME":
                return here.Window is not { IsStatus: false } ? Problem(c, "Only buffers made with /buffer new can be named")
                    : rest.Trim().Length == 0 ? Answer(c, here.Name)
                    : app.RenameWindow(here, rest.Trim()) ? Answer(c, $"This is now {here.Name}") : Problem(c, "There is a buffer by that name already");
            case "LEVEL" or "LEVELS":
                return Change(c, rest, here.Levels, v => here.Levels = v, "Levels");
            case "HIDELEVEL" or "HIDELEVELS":
                return Change(c, rest, here.AllHidden, v => here.AllHidden = v, "Hidden here");
            case "SERVER":
                return Bind(c, rest.Trim());
            case "NUMBER":
                if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted) || wanted is < 1 or > 999)
                {
                    return Problem(c, "/buffer number needs a number from 1 to 999");
                }

                app.SetNumber(here, wanted);
                return Answer(c, $"{here.Title} is buffer {wanted}");
            case "MOVE":
                bool? isMoved = rest.Trim().ToUpperInvariant() switch
                {
                    "UP" or "LEFT" or "PREV" or "PREVIOUS" => app.Layouts.Step(here, -1),
                    "DOWN" or "RIGHT" or "NEXT" => app.Layouts.Step(here, 1),
                    "FIRST" => app.Layouts.Move(here, 1),
                    "LAST" => app.Layouts.Move(here, app.Numbered.Count),
                    var place => int.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out var to) && to is >= 1 and <= 999 ? app.Layouts.Move(here, to) : null,
                };
                return isMoved is null ? Problem(c, "/buffer move needs up, down, first, last or a number")
                    : Answer(c, $"{here.Title} is buffer {app.Numbered.ToList().IndexOf(here) + 1}");
            case "ORDER":
                return Order(c, rest.Trim());
            case "BESIDE" or "BELOW":
                return OpenSplit(c, rest.Trim(), what.Equals("below", StringComparison.OrdinalIgnoreCase));
            case "NEXT_SPLIT":
                return GoTo(c, app.Splits.Neighbor(1), OneOnly);
            case "PREVIOUS_SPLIT" or "PREV_SPLIT":
                return GoTo(c, app.Splits.Neighbor(-1), OneOnly);
            case "SWAP_SPLITS":
                return app.Splits.Swap() ? Answer(c, app.Splits.Describe(app.Splits.Here.Shown!)) : Problem(c, OneOnly);
            case "CLOSE_SPLIT":
                var isOpen = app.IsAt(here);
                return !app.Splits.IsSplit ? Problem(c, OneOnly)
                    : !app.Splits.Close(here) ? Problem(c, $"{here.Title} isn't beside another buffer")
                    : isOpen ? Yes : Answer(c, $"{here.Title} is only in the list now");
            case "GRID":
                return Grid(c, rest.Trim());
            case "ROW_SIZE":
                return SizeRows(c, rest.Trim().TrimEnd('%'));
            case "SPLIT_SIZE":
                return SizeSplit(c, rest.Trim().TrimEnd('%'));
            case "GOTO":
                return int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                    ? GoTo(c, app.Numbered.ElementAtOrDefault(at - 1), $"There is no buffer {at}")
                    : rest.Equals("active", StringComparison.OrdinalIgnoreCase) ? GoTo(c, app.NextWithActivity(), "Nothing unread")
                    : GoTo(c, app.Search(rest) is [{ } found, ..] ? found : null, "No buffer by that name");
            case "LAST":
                return GoTo(c, app.GoingBack(), "There is no last buffer");
            case "ACTIVE":
                return GoTo(c, app.NextWithActivity(rest.Trim().Equals("back", StringComparison.OrdinalIgnoreCase)), "Nothing unread");
            case "NEXT":
                return GoTo(c, app.Neighbor(1), "There is no other buffer");
            case "PREV" or "PREVIOUS":
                return GoTo(c, app.Neighbor(-1), "There is no other buffer");
            default:
                return Problem(c, $"/buffer has no {what}");
        }
    }

    /// <summary>"/buffer status [NETWORK]": opens the Status window, whether it was closed or not.</summary>
    private static Task<bool> Status(CommandCall c, string name)
    {
        var network = name.Length == 0 ? c.Network : NamedNetwork(c.App, name);
        if (network is null)
        {
            return Problem(c, $"There is no network {name}");
        }

        c.App.OpenStatus(network);
        return Yes;
    }

    private const string OneOnly = "Only one buffer is in the window. /buffer beside puts another at its side";

    /// <summary>"/buffer order PLACE": the place in the list, as moving with the keys or the mouse does.</summary>
    private static Task<bool> Order(CommandCall c, string place)
    {
        var order = c.App.ListOrder;
        var here = c.Conversation.Buffer;
        var last = order.Around(here).Count - 1;
        if (place.Equals("name", StringComparison.OrdinalIgnoreCase))
        {
            return order.SortByName(c.Network) ? Answer(c, $"{c.Network.Title} is in the order of names") : Problem(c, $"{c.Network.Title} is in the order of names already");
        }

        var to = place.ToUpperInvariant() switch
        {
            "UP" => order.Around(here).ToList().IndexOf(here) - 1,
            "DOWN" => order.Around(here).ToList().IndexOf(here) + 1,
            "FIRST" => 0,
            "LAST" => last,
            _ => int.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 999 ? number - 1 : (int?)null,
        };
        return to is not { } wanted ? Problem(c, "/buffer order needs up, down, first, last, a number or name")
            : order.Move(here, wanted) ? Answer(c, order.Describe(here))
            : Problem(c, $"{here.Title} is {(wanted <= 0 ? "first" : wanted >= last ? "last" : "there")} already");
    }

    /// <summary>"/buffer beside [NAME or NUMBER]", and the same with below.</summary>
    private static Task<bool> OpenSplit(CommandCall c, string name, bool isBelow)
    {
        var app = c.App;
        if (app.Client is { } client && !client.Can(ClientAbility.Splits))
        {
            return Problem(c, "This AppleCat shows one buffer at a time");
        }

        var where = name.Length == 0 ? c.Conversation.Buffer
            : int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? app.Numbered.ElementAtOrDefault(number - 1)
            : app.Search(name) is [{ } found, ..] ? found : null;
        if (where is null)
        {
            return Problem(c, "No buffer by that name or number");
        }

        // Going to another says where one is. Staying doesn't.
        where = where.Buffer;
        var isThere = app.IsAt(where);
        return app.Splits.Open(where, isBelow) is { } problem ? Problem(c, problem) : isThere ? Answer(c, app.Splits.DescribeAll()) : Yes;
    }

    /// <summary>"/buffer grid [on or off]".</summary>
    private static Task<bool> Grid(CommandCall c, string wish)
    {
        var splits = c.App.Splits;
        bool? isWanted = wish.ToUpperInvariant() switch { "" => !splits.WantsGrid, "ON" => true, "OFF" => false, _ => null };
        if (isWanted is not { } isGrid)
        {
            return Problem(c, "/buffer grid is on or off");
        }

        splits.Arrange(isGrid);
        return Answer(c, !isGrid ? splits.IsSplit ? splits.DescribeAll() : "No grid" : splits.IsGrid ? splits.DescribeAll() : "Three or four buffers will be in two rows");
    }

    private static Task<bool> SizeRows(CommandCall c, string size)
    {
        var splits = c.App.Splits;
        if (!splits.IsGrid)
        {
            return Problem(c, "The buffers aren't in two rows. /buffer grid puts three or four that way");
        }

        if (size.Length > 0)
        {
            if (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent is < 10 or > 90)
            {
                return Problem(c, "/buffer row_size needs a number from 10 to 90, for percent of the height");
            }

            splits.ResizeRows(percent);
        }

        return Answer(c, $"The first row has {Math.Round(splits.FirstRow)}% of the height");
    }

    private static Task<bool> SizeSplit(CommandCall c, string size)
    {
        var splits = c.App.Splits;
        if (!splits.IsSplit || splits.Of(c.Conversation) is not { } split)
        {
            return Problem(c, OneOnly);
        }

        if (size.Length > 0)
        {
            if (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent is < 10 or > 90)
            {
                return Problem(c, "/buffer split_size needs a number from 10 to 90, for percent of the window");
            }

            splits.Resize(split, percent);
        }

        return Answer(c, $"{c.Conversation.Buffer.Title}, {splits.PercentOf(split)}%");
    }

    private static string NetworkOf(Conversation window) =>
        window.Window is { Network.Length: 0 } ? "every network" : window.Network.Title;

    private const string NoParts = "This buffer has no channels or chats in it. /buffer add puts some in one that you made with /buffer new";

    /// <summary>Prefer a part that isn't in this buffer yet, then the network in use or the one just left.</summary>
    private static (Conversation? Part, string? Problem) OpenTalk(CommandCall c, string name, Conversation? buffer = null, ChatNetwork? network = null)
    {
        bool Fits(Conversation p) => p.IsTalk && (network is null || p.Network == network);
        var found = c.App.AllConversations.Where(p => Fits(p) && p.Network.Names.Equals(p.Name, name)).ToList();
        if (found.Count == 0)
        {
            found = c.App.Search(name).Where(Fits).ToList();
        }

        if (found.Count == 0)
        {
            return (null, $"{name} isn't open. Join the channel or open the chat first");
        }

        if (buffer is not null && found.Exists(p => p.Buffer != buffer))
        {
            found.RemoveAll(p => p.Buffer == buffer);
        }

        if (found.Count == 1)
        {
            return (found[0], null);
        }

        var here = c.Conversation.IsTalk || c.Conversation.Window is { Network.Length: > 0 } ? c.Network : null;
        var previous = c.App.Previous?.Network;
        var wanted = found.Find(p => p.Network == here) ?? found.Find(p => p.Network == previous);
        if (wanted is not null)
        {
            return (wanted, null);
        }

        var networks = found.Select(p => p.Network.Title).Distinct().ToList();
        if (networks.Count == 1)
        {
            return (found[0], null);
        }

        var example = networks[0].Contains(' ', StringComparison.Ordinal) ? $"\"{networks[0]}\"" : networks[0];
        return (null, $"{name} is open on {Wording.Names(networks)}. /buffer add -network {example} {name}");
    }

    private static Task<bool> AddParts(CommandCall c, Conversation here, string names)
    {
        if (ChatApp.WhyNotShared(here) is { } whyNot)
        {
            return Problem(c, whyNot);
        }

        var typed = CommandOptions.Read(names, OpenOptions);
        if (typed.Problem is { } problem)
        {
            return Problem(c, problem);
        }

        var network = typed.Has("network") ? NamedNetwork(c.App, typed["network"]) : null;
        if (typed.Has("network") && network is null)
        {
            return Problem(c, $"There is no network {typed["network"]}");
        }

        List<Conversation> parts = [];
        foreach (var word in typed.Words)
        {
            var (part, why) = OpenTalk(c, word, here, network);
            if (part is null)
            {
                return Problem(c, why!);
            }

            parts.Add(part);
        }

        string Name(Conversation part) => network is not null && parts.Contains(part) ? $"{part.Title} on {network.Title}" : part.TalkName;
        return parts.Count == 0 ? Problem(c, "/buffer add needs a channel or nick")
            : Hold(c, here, parts) == 0 ? Problem(c, $"{Wording.Names([.. parts.Select(Name)])} {(parts.Count == 1 ? "is" : "are")} in {here.Buffer.Name} already")
            : Answer(c, Together(here.Buffer, Name));
    }

    /// <summary>Puts them in, and gives how many weren't there yet.</summary>
    private static int Hold(CommandCall c, Conversation here, IReadOnlyList<Conversation> parts) => parts.Count(p => c.App.Share(here, p));

    /// <summary>What a buffer shows now.</summary>
    private static string Together(Conversation buffer, Func<Conversation, string>? name = null)
    {
        var names = Wording.Names([.. buffer.Parts.Select(name ?? (p => p.TalkName))]);
        return buffer.Window is { IsFromTalk: true } ? $"{names} are in one buffer" : $"{buffer.Name} has {names}";
    }

    /// <summary>"/buffer item": next, previous and goto are other words for next_channel, previous_channel and talk.</summary>
    private static Task<bool> Item(CommandCall c, Conversation here, string text)
    {
        var (what, rest) = CommandCall.Split(text);
        rest = rest.Trim();
        switch (what.ToUpperInvariant())
        {
            case "NEXT":
                return Window(c.With("next_channel"));
            case "PREV" or "PREVIOUS":
                return Window(c.With("previous_channel"));
            case "GOTO":
                return int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                    ? here.Parts.ElementAtOrDefault(at - 1) is { } wanted ? TalkTo(c, wanted) : Problem(c, $"This buffer has no channel or chat {at}")
                    : Window(c.With("talk " + rest));
            case "MOVE" when rest.Length > 0:
                return MoveItem(c, rest);
            default:
                return Problem(c, "/buffer item needs next, previous, goto NAME, or move NUMBER or NAME");
        }
    }

    /// <summary>To a buffer by its number or the name the user gave it. A channel or nick comes here instead.</summary>
    private static Task<bool> MoveItem(CommandCall c, string name)
    {
        var isNumber = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
        var to = isNumber ? c.App.Numbered.ElementAtOrDefault(number - 1)
            : c.App.Windows.FirstOrDefault(w => w.Window is { IsStatus: false } && w.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (to is null)
        {
            return isNumber ? Problem(c, $"There is no buffer {number}") : AddParts(c, c.Conversation, name);
        }

        return !c.Conversation.IsTalk ? Problem(c, "Only a channel or private chat can be moved")
            : ChatApp.WhyNotShared(to) is { } whyNot ? Problem(c, whyNot)
            : !c.App.Share(to, c.Conversation) ? Problem(c, $"{c.Conversation.Title} is there already")
            : Answer(c, Together(c.Conversation.Buffer));
    }

    /// <summary>Closes the buffers with these numbers. Protected ones stay.</summary>
    private static Task<bool> CloseRange(CommandCall c, int first, int last)
    {
        var numbered = c.App.Numbered.ToList();
        var chosen = numbered.Where((b, i) => b is not null && i + 1 >= Math.Min(first, last) && i + 1 <= Math.Max(first, last)).Select(b => b!).ToList();
        if (chosen.Count == 0)
        {
            return Problem(c, first == last ? $"There is no buffer {first}" : $"There are no buffers from {first} to {last}");
        }

        List<string> staying = [], closed = [];
        foreach (var buffer in chosen)
        {
            if (buffer.IsProtected || (buffer.IsStatus && !c.App.CloseStatus(buffer)))
            {
                staying.Add(buffer.Title);
                continue;
            }

            closed.Add(buffer.Title);
            if (!buffer.IsStatus)
            {
                _ = buffer.Network.CloseAsync(buffer);
            }
        }

        var stays = staying.Count == 0 ? "" : $"{Wording.Names(staying)} {(staying.Count == 1 ? "stays" : "stay")} open";
        return closed.Count == 0 ? Problem(c, stays) : Answer(c, $"Closed {Wording.Names(closed)}{(stays.Length > 0 ? ". " + stays : "")}");
    }

    private static Conversation? PartOf(CommandCall c, Conversation here, string name, bool next = false)
    {
        if (name.Length == 0)
        {
            return null;
        }

        if (here.Parts.FirstOrDefault(p => $"{p.Title} on {p.Network.Title}".Equals(name, StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            return named;
        }

        var found = here.Parts.Where(p => p.Network.Names.Equals(p.Name, name)).ToList();
        if (found.Count == 0)
        {
            return here.Parts.FirstOrDefault(p => p.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        }

        var at = found.IndexOf(c.Conversation);
        return at < 0 ? found[0] : next ? found[(at + 1) % found.Count] : found[at];
    }

    private static Task<bool> RemovePart(CommandCall c, Conversation here, string name)
    {
        var part = name.Length == 0 ? c.Conversation.IsPart ? c.Conversation : null : PartOf(c, here, name);
        var title = part?.TalkName;
        return here.Parts.Count == 0 ? Problem(c, NoParts)
            : part is null || !c.App.Release(part) ? Problem(c, name.Length == 0 ? "Which one? /buffer remove needs its name" : $"{here.Name} doesn't have {name}")
            : Answer(c, $"{title} has its own place in the list again");
    }

    private static Task<bool> TalkTo(CommandCall c, Conversation part)
    {
        // Going to one says which it is. Staying doesn't.
        if (c.App.Current == part)
        {
            return Answer(c, $"To {part.TalkName}");
        }

        c.App.Current = part;
        return Yes;
    }

    /// <summary>"/buffer new NAME [LEVELS, CHANNELS or NICKS]". Those are the last words that are one of them; the rest is the name.</summary>
    private static Task<bool> New(CommandCall c, string text)
    {
        var words = CommandCall.Words(text);
        var count = words.Length;
        var levels = Levels.None;
        List<string> taken = [];
        List<Conversation> parts = [];

        // The first word is always the name, even if it is called like a level.
        while (count > 1)
        {
            var one = Levels.None;
            if (LevelText.Change(words[count - 1], ref one) is null)
            {
                words[count - 1] = words[count - 1].ToUpperInvariant();
                taken.Insert(0, words[count - 1]);
            }
            else if (c.Network.Rules.IsChannel(words[count - 1]) || c.Network.Find(words[count - 1]) is { IsPrivate: true })
            {
                var (part, why) = OpenTalk(c, words[count - 1]);
                if (part is null)
                {
                    return Problem(c, why!);
                }

                parts.Insert(0, part);
            }
            else
            {
                break;
            }

            count--;
        }

        if (words.Length == 0)
        {
            return Problem(c, "/buffer new needs a name");
        }

        LevelText.Change(string.Join(' ', taken), ref levels);
        var name = string.Join(' ', words.Take(count));
        if (c.App.AddWindow(name, levels) is not { } made)
        {
            return Problem(c, "There is a buffer by that name already");
        }

        c.App.Current = made;
        Hold(c, made, parts);
        return Answer(c, made.Name + (parts.Count == 0 ? "" : $" has {Wording.Names([.. parts.Select(p => p.TalkName)])}") + (parts.Count > 0 && made.Levels == Levels.None ? "" : $", {LevelText.Write(made.Levels)}"));
    }

    private static Task<bool> Change(CommandCall c, string text, Levels now, Action<Levels> keep, string title)
    {
        if (LevelText.Change(text, ref now) is { } wrong)
        {
            return Problem(c, $"There is no level {wrong}");
        }

        if (text.Trim().Length > 0)
        {
            keep(now);
        }

        return Answer(c, $"{title}: {LevelText.Write(now)}");
    }

    private static Task<bool> Bind(CommandCall c, string name)
    {
        var here = c.Conversation.Buffer;
        if (here.Window is not { } config)
        {
            return Problem(c, "Only buffers made with /buffer new can change network");
        }

        var (first, after) = CommandCall.Split(name);
        if (first.ToUpperInvariant() is "-STICKY" or "-UNSTICKY")
        {
            config.KeepsNetwork = first.Equals("-sticky", StringComparison.OrdinalIgnoreCase);
            c.App.SaveSoon();
            name = after.Trim();
            if (name.Length == 0)
            {
                return Answer(c, config.KeepsNetwork ? $"Going to the next one in {here.Name} stays on {c.Network.Title}" : $"Going to the next one in {here.Name} can change the network");
            }
        }

        if (here.IsStatus)
        {
            return name.Length == 0 ? Answer(c, $"Commands go to {c.Network.Title}")
                : NamedNetwork(c.App, name) is { } its ? TalkTo(c, its.Server) : Problem(c, $"There is no network {name}");
        }

        if (name.Length == 0)
        {
            return Answer(c, $"Lines from {NetworkOf(here)}. Commands go to {here.Network.Title}");
        }

        if (name is "*" || name.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            c.App.BindWindow(here, null);
        }
        else if (c.App.Networks.FirstOrDefault(n => n.Title.StartsWith(name, StringComparison.OrdinalIgnoreCase)) is { } network)
        {
            c.App.BindWindow(here, network);
        }
        else
        {
            return Problem(c, $"There is no network {name}");
        }

        return Answer(c, $"Lines from {NetworkOf(here)}");
    }

    private static Task<bool> GoTo(CommandCall c, Conversation? where, string otherwise)
    {
        if (where is null)
        {
            return Problem(c, otherwise);
        }

        c.App.Current = where;
        return Yes;
    }

    /// <summary>Lists something. What was encrypted isn't for scripts here either (<paramref name="isSecret"/>).</summary>
    private static void Show(CommandCall c, string text, bool isSecret = false)
    {
        if (c.App.IsHushed)
        {
            return;
        }

        var line = c.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, c.Network.Present);
        line.IsCopyOfSecret = isSecret;
        c.Conversation.Add(line);
        c.Listed.Add(c.App.Wording.Answered(line));
        c.HasListedSecrets |= isSecret;
    }
}
