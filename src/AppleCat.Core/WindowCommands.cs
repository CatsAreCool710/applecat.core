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
        var here = c.Conversation;
        var (what, rest) = CommandCall.Split(c.Rest);
        if (int.TryParse(what, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return GoTo(c, app.Numbered.ElementAtOrDefault(number - 1), $"There is no window {number}");
        }

        switch (what.ToUpperInvariant())
        {
            case "" or "LIST":
                foreach (var (index, window) in app.Numbered.Index().Where(w => w.Item is not null))
                {
                    Show(c, $"{index + 1}. {window!.Spoken}{(window.Kind == ConversationKind.Server ? "" : $", {NetworkOf(window)}")}, {LevelText.Write(window.Levels)}");
                }

                return Answer(c, Listed(c, Wording.Count(c.Listed.Count, "window", "windows")));
            case "NEW":
                return New(c, rest);
            case "CLOSE":
                if (here.Kind == ConversationKind.Server)
                {
                    return Problem(c, "A network's own window can't be closed");
                }

                _ = here.Network.CloseAsync(here);
                return Yes;
            case "NAME":
                return here.Window is null ? Problem(c, "Only windows made with /window new can be named")
                    : rest.Trim().Length == 0 ? Answer(c, here.Name)
                    : app.RenameWindow(here, rest.Trim()) ? Answer(c, $"This is now {here.Name}") : Problem(c, "There is a window by that name already");
            case "LEVEL" or "LEVELS":
                return Change(c, rest, here.Levels, v => here.Levels = v, "Levels");
            case "HIDELEVEL" or "HIDELEVELS":
                return Change(c, rest, here.AllHidden, v => here.AllHidden = v, "Hidden here");
            case "SERVER":
                return Bind(c, rest.Trim());
            case "NUMBER":
                if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted) || wanted is < 1 or > 999)
                {
                    return Problem(c, "/window number needs a number from 1 to 999");
                }

                app.SetNumber(here, wanted);
                return Answer(c, $"{here.Title} is window {wanted}");
            case "MOVE":
                bool? isMoved = rest.Trim().ToUpperInvariant() switch
                {
                    "UP" or "LEFT" or "PREV" or "PREVIOUS" => app.Layouts.Step(here, -1),
                    "DOWN" or "RIGHT" or "NEXT" => app.Layouts.Step(here, 1),
                    "FIRST" => app.Layouts.Move(here, 1),
                    "LAST" => app.Layouts.Move(here, app.Numbered.Count),
                    var place => int.TryParse(place, NumberStyles.None, CultureInfo.InvariantCulture, out var to) && to is >= 1 and <= 999 ? app.Layouts.Move(here, to) : null,
                };
                return isMoved is null ? Problem(c, "/window move needs up, down, first, last or a number")
                    : Answer(c, $"{here.Title} is window {app.Numbered.ToList().IndexOf(here) + 1}");
            case "GOTO":
                return int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                    ? GoTo(c, app.Numbered.ElementAtOrDefault(at - 1), $"There is no window {at}")
                    : rest.Equals("active", StringComparison.OrdinalIgnoreCase) ? GoTo(c, app.NextWithActivity(), "Nothing unread")
                    : GoTo(c, app.Search(rest) is [{ } found, ..] ? found : null, "No window by that name");
            case "LAST":
                return GoTo(c, app.Previous, "There is no last window");
            case "ACTIVE":
                return GoTo(c, app.NextWithActivity(rest.Trim().Equals("back", StringComparison.OrdinalIgnoreCase)), "Nothing unread");
            case "NEXT":
                return GoTo(c, app.Neighbor(1), "There is no other window");
            case "PREV" or "PREVIOUS":
                return GoTo(c, app.Neighbor(-1), "There is no other window");
            default:
                return Problem(c, $"/window has no {what}");
        }
    }

    private static string NetworkOf(Conversation window) =>
        window.Window is { Network.Length: 0 } ? "every network" : window.Network.Title;

    /// <summary>"/window new NAME [LEVELS]". The levels are the last words that are levels; the rest is the name.</summary>
    private static Task<bool> New(CommandCall c, string text)
    {
        var words = CommandCall.Words(text);
        var count = words.Length;
        var levels = Levels.None;

        // The first word is always the name, even if it is called like a level.
        while (count > 1)
        {
            var one = Levels.None;
            if (LevelText.Change(words[count - 1], ref one) is not null)
            {
                break;
            }

            count--;
        }

        if (words.Length == 0)
        {
            return Problem(c, "/window new needs a name");
        }

        LevelText.Change(string.Join(' ', words.Skip(count)), ref levels);
        var name = string.Join(' ', words.Take(count));
        if (c.App.AddWindow(name, levels) is not { } made)
        {
            return Problem(c, "There is a window by that name already");
        }

        c.App.Current = made;
        return Answer(c, $"{made.Name}, {LevelText.Write(made.Levels)}");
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
        var here = c.Conversation;
        if (here.Window is null)
        {
            return Problem(c, "Only windows made with /window new can change network");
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

        var line = c.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, c.App.Clock.GetUtcNow());
        line.IsCopyOfSecret = isSecret;
        c.Conversation.Add(line);
        c.Listed.Add(c.App.Wording.Answered(line));
        c.HasListedSecrets |= isSecret;
    }
}
