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

using System.Text;
using AppleCat.Irc.Net;
using AppleCat.Irc.Text;

namespace AppleCat.Core;

/// <summary>What can be done with a text that would fill a conversation.</summary>
public enum PasteChoice
{
    /// <summary>Upload it, and send the link.</summary>
    Upload,
    InOneLine,
    AsItIs,

    /// <summary>Put it on a paste site with <see cref="Uploads.PasteAsync"/>, and send the link.</summary>
    Site,
}

/// <summary>What happens with a long text.</summary>
public enum LongPaste
{
    Ask,
    Upload,
    OneLine,
    Send,
    PasteSite,
}

/// <summary>
/// Asks before a long text goes out, as it was most likely pasted: by mistake, or without a thought
/// for how many messages it makes.
/// </summary>
public static class PasteGuard
{
    /// <summary>
    /// How many messages a text makes, when that is so many that the user should be asked first, or
    /// null to send it at once. A single long line counts as the messages it is broken into.
    /// </summary>
    public static int? Asks(Conversation where, string text)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(text);
        var most = where.Network.App.Preferences.PasteAsksFrom;
        return most > 0 && Pieces(where, text) is { Length: var count } && count >= most ? count : null;
    }

    /// <summary>What the user wants done with every such text without a question, where that is possible, or null to ask.</summary>
    public static PasteChoice? Usual(Conversation where, string text)
    {
        ArgumentNullException.ThrowIfNull(where);
        PasteChoice? usual = where.Network.App.Preferences.LongPaste switch
        {
            LongPaste.Upload => PasteChoice.Upload,
            LongPaste.OneLine => PasteChoice.InOneLine,
            LongPaste.Send => PasteChoice.AsItIs,
            LongPaste.PasteSite => PasteChoice.Site,
            _ => null,
        };

        // A command isn't what anyone thinks of when choosing that.
        return usual is { } choice && !IsCommand(where, text) && Choices(where, text).Any(c => c.Choice == choice) ? choice : null;
    }

    /// <summary>
    /// The choices, with what each does in words. The first is what fills a conversation the least,
    /// for whoever presses Enter once too often. A command can't be uploaded.
    /// </summary>
    public static IReadOnlyList<(PasteChoice Choice, string Text)> Choices(Conversation where, string text)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(text);
        var (network, pieces) = (where.Network, Pieces(where, text));
        List<(PasteChoice, string)> choices = [];

        // What is encrypted here, or about to be, would be there for everyone with the link.
        var isSecret = where.IsEncrypted || network.Otr.StateOf(where.Name) != OtrState.Off;
        if (!IsCommand(where, text) && !isSecret && SiteOf(where) is { } site)
        {
            choices.Add((PasteChoice.Upload, $"Upload it to {site.Host} as a text file, and send the link"));
        }

        if (text.Trim().Contains('\n', StringComparison.Ordinal))
        {
            choices.Add((PasteChoice.InOneLine, "Join it into one line"));
        }

        var wait = Wait(network.FoundBouncer == Irc.Session.BouncerKind.None ? network.PaceNow : SendPace.None, pieces);
        choices.Add((PasteChoice.AsItIs, IsTogether(where, text)
            ? $"Send it as one message with {pieces.Length} lines"
            : $"Send it as {pieces.Length} messages{(wait >= TimeSpan.FromSeconds(5) ? $", which takes about {Wording.Duration(wait)}" : "")}"));

        // Last, as others can read it: nobody should end up there by pressing Enter once too often.
        if (!IsCommand(where, text) && !where.IsEncrypted && where.Network.IsConnected && network.App.PasteSite is { } paste)
        {
            choices.Add((PasteChoice.Site, $"Put it on {paste.Name}{(paste.Days is { } days ? $" for {Phrases.Count(days, "day")}" : "")}{(paste.Encrypts ? ", encrypted," : ",")} and send the link. Anyone who has the link can read it"));
        }

        return choices;
    }

    /// <summary>The question, for the title of a window.</summary>
    public static string Question(Conversation where, string text, int count)
    {
        ArgumentNullException.ThrowIfNull(where);
        ArgumentNullException.ThrowIfNull(text);
        return IsCommand(where, text) ? $"This command makes {count} messages" : $"Send {count} messages to {where.Title}";
    }

    private static bool IsCommand(Conversation where, string text) => Commands.IsCommand(text.TrimStart(), where.Network.App.Preferences);

    private static bool IsTogether(Conversation where, string text) =>
        where.Network.Can("draft/multiline") && !IsCommand(where, text) && !where.IsEncrypted && text.Trim().Contains('\n', StringComparison.Ordinal);

    /// <summary>Where uploads go from here, or null.</summary>
    private static Uri? SiteOf(Conversation where) =>
        !where.Network.IsConnected ? null
        : where.Network.Rules.FileHost
            ?? (Uri.TryCreate(where.Network.App.Preferences.UploadSite.Trim(), UriKind.Absolute, out var own) && own.Scheme == "https" ? own : null);

    private static System.Collections.Immutable.ImmutableArray<string> Pieces(Conversation where, string text)
    {
        // What a line has besides the text: our address, the command and the target.
        var name = Encoding.UTF8.GetByteCount(where.Name);
        return MessageSplitter.Split(text, Math.Max(where.Network.Rules.LineLength - 100 - name, 64), null, where.Network.Preferences.SplitMarks);
    }

    /// <summary>How long it takes until all are out, as servers throw out those who send too fast.</summary>
    internal static TimeSpan Wait(SendPace pace, IReadOnlyCollection<string> pieces)
    {
        var all = pieces.Aggregate(TimeSpan.Zero, (sum, p) => sum + pace.PerLine + TimeSpan.FromSeconds((Encoding.UTF8.GetByteCount(p) + 30.0) / pace.BytesPerSecond));
        return all > pace.Burst ? all - pace.Burst : TimeSpan.Zero;
    }
}
