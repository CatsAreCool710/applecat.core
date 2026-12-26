using System.Text;
using AppleCat.Irc.Protocol;
using AppleCat.Core;

namespace AppleCat.Tests;

public sealed class ToolTests
{
    [Theory]
    [InlineData("hi ann!", true)]
    [InlineData("ANN: hi", true)]
    [InlineData("\u0002an\u0002n", true)]
    [InlineData("anna", false)]
    [InlineData("ann-marie", false)]
    [InlineData("joann ann_ ann", true)]
    [InlineData("we have CATS today", true)]
    [InlineData("", false)]
    public void Finds_mentions(string text, bool isMention) =>
        Assert.Equal(isMention, Mentions.IsIn(text, "ann", ["cats", ""], CaseMapping.Rfc1459));

    [Theory]
    [InlineData("see https://example.org/a_(b).", "https://example.org/a_(b)")]
    [InlineData("(https://example.org/x)", "https://example.org/x")]
    [InlineData("www.example.org, and #cats!", "https://www.example.org|#cats")]
    [InlineData("https://example.org/#top", "https://example.org/#top")]
    [InlineData("javascript:alert(1) file:///c:/x", "")]
    [InlineData("1#2 a#b C# is #1", "#1")]
    [InlineData("https://", "")]
    public void Finds_links(string text, string links) =>
        Assert.Equal(links, string.Join('|', Links.Find(text, ServerRules.Default).Select(l => l.Target)));

    [Theory]
    [InlineData("https://example.org", true)]
    [InlineData("file:///c:/windows/system32/calc.exe", false)]
    [InlineData("ms-settings:", false)]
    [InlineData("C:\\Windows", false)]
    public void Opens_only_safe_links(string target, bool isSafe) => Assert.Equal(isSafe, Links.IsSafe(target));

    [Theory]
    [InlineData("irc://irc.example.org/cats", "irc.example.org", 6697, true, "#cats", null)]
    [InlineData("irc://irc.example.org:6667/#cats", "irc.example.org", 6667, false, "#cats", null)]
    [InlineData("ircs://irc.example.org:7000/%23%23c?key", "irc.example.org", 7000, true, "##c", "key")]
    [InlineData("irc://irc.example.org", "irc.example.org", 6697, true, null, null)]
    public void Reads_irc_links(string text, string host, int port, bool tls, string? channel, string? key) =>
        Assert.Equal(new IrcLink(host, port, tls, channel, key), IrcLink.Parse(text));

    [Theory]
    [InlineData("https://example.org")]
    [InlineData("irc://h/a%0d%0aQUIT")]
    public void Refuses_other_links(string text) => Assert.Null(IrcLink.Parse(text));

    [Fact]
    public void Tones_are_wave_files_that_get_quieter()
    {
        var loud = Tones.For(AlertKind.Mention, 100);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(loud, 0, 4));
        Assert.Equal(loud.Length - 8, BitConverter.ToInt32(loud, 4));
        Assert.Equal(loud.Length - 44, BitConverter.ToInt32(loud, 40));
        Assert.All(Tones.For(AlertKind.Mention, 0)[44..], b => Assert.Equal(0, b));
        static int Peak(byte[] wave) => Enumerable.Range(22, (wave.Length / 2) - 22).Max(i => Math.Abs((int)BitConverter.ToInt16(wave, i * 2)));
        Assert.True(Peak(loud) > 2 * Peak(Tones.For(AlertKind.Mention, 50)));
    }

    [Fact]
    public async Task Completes_nicks_channels_and_commands()
    {
        await using var t = new TestApp();
        var where = t.Network.Open("#cats", ConversationKind.Channel);
        where.SetPeople([.. new[] { "anna", "Andy", "bob" }.Select(n => new Irc.Session.ChannelMember(new(n), ""))]);
        t.Network.Handle(new Irc.Session.MessageEvent
        {
            Sender = new IrcSource("bob"),
            Conversation = "#cats",
            Text = "x",
            Kind = Irc.Session.MessageKind.Message,
            Time = DateTimeOffset.Now,
        });
        t.Network.Handle(new Irc.Session.MessageEvent
        {
            Sender = new IrcSource("anna"),
            Conversation = "#cats",
            Text = "y",
            Kind = Irc.Session.MessageKind.Message,
            Time = DateTimeOffset.Now,
        });

        var first = Completion.Start(where, "an", 2)!;
        first.Move(1);
        Assert.Equal(("anna: ", 6, "anna"), (first.Text, first.Caret, first.Chosen));
        first.Move(1);
        Assert.Equal("Andy: ", first.Text);
        first.Move(1);
        Assert.Equal("anna: ", first.Text);

        var middle = Completion.Start(where, "hi @bo there", 6)!;
        middle.Move(-1);
        Assert.Equal(("hi @bob there", 8), (middle.Text, middle.Caret));
        var command = Completion.Start(where, "/joi", 4)!;
        command.Move(1);
        Assert.Equal("/join ", command.Text);
        var channel = Completion.Start(where, "see #c", 6)!;
        channel.Move(1);
        Assert.Equal("see #cats ", channel.Text);
        Assert.Null(Completion.Start(where, "zzz", 3));
        Assert.Null(Completion.Start(where, "", 0));
        Assert.Null(Completion.Start(where, "an ", 3));
    }

    [Fact]
    public void Commands_have_names_of_their_own()
    {
        var names = Commands.All.SelectMany(c => c.Aliases.Prepend(c.Name)).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Commands.All, c => Assert.NotEmpty(c.About));
    }
}
