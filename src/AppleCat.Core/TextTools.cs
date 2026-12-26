using System.Collections.Immutable;
using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>Finds a nick or another word in a message.</summary>
public static class Mentions
{
    public static bool IsIn(string text, string nick, IEnumerable<string> words, CaseMapping mapping)
    {
        var plain = mapping.Fold(Irc.Text.FormattedText.Strip(text));
        return Has(plain, mapping.Fold(nick)) || words.Any(w => Has(plain, mapping.Fold(w.Trim())));
    }

    private static bool Has(string text, string word)
    {
        if (word.Length == 0)
        {
            return false;
        }

        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            // "ann" isn't in "anna", nor in "ann-marie" or "ann_", which are nicks of their own.
            if ((i == 0 || !IsNickLetter(text[i - 1])) && (i + word.Length == text.Length || !IsNickLetter(text[i + word.Length])))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNickLetter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-' or '|' or '`';
}

/// <summary>A piece of text that is a link: a web address, or a channel to join.</summary>
public readonly record struct Link(int Start, int Length, string Target, bool IsChannel);

/// <summary>Finds links in plain text.</summary>
public static partial class Links
{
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
        if (word.Length == 0)
        {
            return null;
        }

        var network = conversation.Network;
        IEnumerable<string> choices;
        if (start == 0 && word[0] == '/' && !word.StartsWith("//", StringComparison.Ordinal))
        {
            choices = Commands.All.Select(c => "/" + c.Name).Order(StringComparer.Ordinal);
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

        var fitting = choices.Where(c => c.StartsWith(word, StringComparison.OrdinalIgnoreCase)).Distinct(network.Names).ToList();
        return word.Length == 0 || fitting.Count == 0 ? null
            : new Completion(fitting, text[..start], text[caret..], start == 0 && fitting[0][0] != '/' && !network.Rules.IsChannel(fitting[0]));
    }

    /// <summary>Goes to the next choice, or the one before.</summary>
    public void Move(int step)
    {
        _at = _at < 0 && step < 0 ? _choices.Count - 1 : (_at + step + _choices.Count) % _choices.Count;
        Chosen = _choices[_at];
        var word = Chosen + (_isFirst ? ": " : " ");
        Text = _before + word + (_after.StartsWith(' ') ? _after[1..] : _after);
        Caret = _before.Length + word.Length;
    }
}

/// <summary>Short sounds, made rather than recorded, as WAV files in memory.</summary>
public static class Tones
{
    private const int Rate = 44100;

    /// <summary>The sound for something, at a volume from 0 to 100.</summary>
    public static byte[] For(AlertKind kind, int volume) => Make(volume, kind switch
    {
        AlertKind.Mention => [(880, 90), (1175, 90), (1568, 160)],
        AlertKind.PrivateMessage => [(784, 100), (1175, 170)],
        AlertKind.Connected => [(523, 90), (784, 140)],
        AlertKind.Disconnected => [(523, 110), (349, 200)],
        AlertKind.Failure => [(220, 120), (196, 200)],
        _ => [(660, 60)],
    });

    internal static byte[] Make(int volume, (double Hertz, int Milliseconds)[] notes)
    {
        var loudness = Math.Pow(Math.Clamp(volume, 0, 100) / 100.0, 2) * 0.6;
        var samples = new List<short>();
        foreach (var (hertz, milliseconds) in notes)
        {
            var count = Rate * milliseconds / 1000;
            for (var i = 0; i < count; i++)
            {
                // Fades in and out, so that it doesn't click.
                var edge = Math.Min(1, Math.Min(i, count - i) / (Rate * 0.008));
                var angle = 2 * Math.PI * hertz * i / Rate;
                var wave = (Math.Sin(angle) + (0.25 * Math.Sin(2 * angle))) / 1.25;
                samples.Add((short)(wave * edge * (1 - (0.6 * i / count)) * loudness * short.MaxValue));
            }
        }

        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file);
        var size = samples.Count * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + size);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(size);
        samples.ForEach(writer.Write);
        writer.Flush();
        return file.ToArray();
    }
}
