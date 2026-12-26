using System.Collections.Immutable;
using System.Globalization;

namespace AppleCat.Core;

/// <summary>The commands for windows and settings, named as usual on IRC.</summary>
public static partial class Commands
{
    private static readonly ImmutableArray<Option> Options =
    [
        Of("speech_levels", "Lines that are spoken", p => p.SpokenLevels, (p, v) => p.SpokenLevels = v, Preferences.UsualSpokenLevels),
        Of("hide_levels", "Lines that aren't shown", p => p.HiddenLevels, (p, v) => p.HiddenLevels = v, Levels.None),
        Of("activity_levels", "Lines that count as unread", p => p.ActivityLevels, (p, v) => p.ActivityLevels = v, Preferences.UsualActivityLevels),
        Of("autocreate_query_level", "Private lines that open a chat", p => p.ChatLevels, (p, v) => p.ChatLevels = v, Preferences.UsualChatLevels),
        Of("window_default_level", "Levels of windows that have none of their own", p => p.DefaultLevels, (p, v) => p.DefaultLevels = v, Levels.None),
        Of("timestamp_level", "Lines that have a time", p => p.TimeLevels, (p, v) => p.TimeLevels = v, Levels.All),
        Of("window_check_level_first", "Windows by level go before channels and chats", p => p.ChecksLevelFirst, (p, v) => p.ChecksLevelFirst = v),
        Of("timestamps", "The time in the list", p => p.ListTime != TimePlace.None, (p, v) => p.ListTime = v ? TimePlace.Before : TimePlace.None),
        new("timestamp_format", "How the time is written: system, 24, 12 or a pattern such as HH:mm:ss", p => p.TimeFormat switch
        {
            TimeFormat.Hours24 => "24",
            TimeFormat.Hours12 => "12",
            TimeFormat.Custom => p.TimePattern,
            _ => "system",
        }, (p, v) =>
        {
            p.TimeFormat = v.ToUpperInvariant() switch { "SYSTEM" => TimeFormat.System, "24" => TimeFormat.Hours24, "12" => TimeFormat.Hours12, _ => TimeFormat.Custom };
            p.TimePattern = p.TimeFormat == TimeFormat.Custom ? v : p.TimePattern;
            return null;
        }),
        Of("sound_flood", "Milliseconds between sounds", p => p.SoundGap, (p, v) => p.SoundGap = v, 5000),
        Of("alert_flood", "Milliseconds between sounds of mentions and private messages", p => p.AlertGap, (p, v) => p.AlertGap = v, 5000),
    ];

    /// <summary>A setting by its name. <paramref name="Write"/> gives what is wrong with a value, or null.</summary>
    private sealed record Option(string Name, string About, Func<Preferences, string> Read, Func<Preferences, string, string?> Write);

    private static Option Of(string name, string about, Func<Preferences, Levels> read, Action<Preferences, Levels> write, Levels usual) =>
        new(name, about, p => LevelText.Write(read(p)), (p, text) =>
        {
            var levels = read(p);
            var wrong = LevelText.Change(text, ref levels, replaces: true, usual);
            write(p, levels);
            return wrong is null ? null : $"There is no level {wrong}";
        });

    private static Option Of(string name, string about, Func<Preferences, bool> read, Action<Preferences, bool> write) =>
        new(name, about, p => read(p) ? "on" : "off", (p, text) =>
        {
            if (text.ToUpperInvariant() is not ("ON" or "OFF" or "TOGGLE") and var wanted)
            {
                return $"{name} is on or off, not {wanted.ToLowerInvariant()}";
            }

            write(p, text.Equals("toggle", StringComparison.OrdinalIgnoreCase) ? !read(p) : text.Equals("on", StringComparison.OrdinalIgnoreCase));
            return null;
        });

    private static Option Of(string name, string about, Func<Preferences, int> read, Action<Preferences, int> write, int most) =>
        new(name, about, p => read(p).ToString(CultureInfo.InvariantCulture), (p, text) =>
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > most)
            {
                return $"{name} is a number from 0 to {most}";
            }

            write(p, value);
            return null;
        });

    private static Task<bool> Set(CommandCall c)
    {
        var (name, value) = CommandCall.Split(c.Rest);
        var found = Options.Where(o => o.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Find(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } exact)
        {
            found = [exact];
        }

        if (found.Count == 0)
        {
            return Problem(c, $"There is no setting {name}");
        }

        if (value.Length == 0)
        {
            foreach (var option in found)
            {
                Show(c, $"{option.Name} = {option.Read(c.App.Preferences)}{(found.Count > 1 ? $". {option.About}" : "")}");
            }

            return Answer(c, found.Count == 1 ? $"{found[0].Name}: {found[0].Read(c.App.Preferences)}" : $"{found.Count} settings listed");
        }

        if (found.Count > 1)
        {
            return Problem(c, $"Which one: {string.Join(", ", found.Select(o => o.Name))}?");
        }

        if (found[0].Write(c.App.Preferences, value) is { } wrong)
        {
            return Problem(c, wrong);
        }

        c.App.ApplyPreferences();
        return Answer(c, $"{found[0].Name}: {found[0].Read(c.App.Preferences)}");
    }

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
                    Show(c, $"{index + 1}. {window!.Spoken}{(window.Kind == ConversationKind.Server ? "" : $", {Network(window)}")}, {LevelText.Write(window.Levels)}");
                }

                return Answer(c, $"{app.Conversations.Count()} windows listed");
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
                return Change(c, rest, here.Hidden, v => here.Hidden = v, "Hidden here");
            case "SERVER":
                return Bind(c, rest.Trim());
            case "NUMBER":
                if (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var wanted) || wanted is < 1 or > 999)
                {
                    return Problem(c, "/window number needs a number from 1 to 999");
                }

                app.SetNumber(here, wanted);
                return Answer(c, $"{here.Title} is window {wanted}");
            case "GOTO":
                return int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out var at)
                    ? GoTo(c, app.Numbered.ElementAtOrDefault(at - 1), $"There is no window {at}")
                    : rest.Equals("active", StringComparison.OrdinalIgnoreCase) ? GoTo(c, app.NextWithActivity(), "Nothing unread")
                    : GoTo(c, app.Search(rest) is [{ } found, ..] ? found : null, "No window by that name");
            case "LAST":
                return GoTo(c, app.Previous, "There is no last window");
            case "ACTIVE":
                return GoTo(c, app.NextWithActivity(), "Nothing unread");
            case "NEXT":
                return GoTo(c, app.Neighbor(1), "There is no other window");
            case "PREV" or "PREVIOUS":
                return GoTo(c, app.Neighbor(-1), "There is no other window");
            default:
                return Problem(c, $"/window has no {what}");
        }
    }

    private static string Network(Conversation window) =>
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
            return Answer(c, $"Lines from {Network(here)}. Commands go to {here.Network.Title}");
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

        return Answer(c, $"Lines from {Network(here)}");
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

    /// <summary>Puts an answer of several lines where the command was typed, to be read there.</summary>
    private static void Show(CommandCall c, string text) =>
        c.Conversation.Add(c.Network.NewLine(LineKind.Info, Levels.ClientCrap, text, c.App.Clock.GetUtcNow()));
}
