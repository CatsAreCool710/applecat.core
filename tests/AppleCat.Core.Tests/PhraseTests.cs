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

namespace AppleCat.Core.Tests;

public sealed class PhraseTests
{
    [Theory]
    [InlineData(".")]
    [InlineData("")]
    public void A_refused_nick_and_a_disconnect_end_a_sentence_once(string stop) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(new Irc.Session.NickRefusedEvent("ann", "ann477", "Nickname is already in use" + stop));
        Assert.Contains("already in use. Trying ann477", t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);
        var lost = new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Lost,
            "An existing connection was forcibly closed by the remote host" + stop, TimeSpan.FromSeconds(2), null);
        Assert.EndsWith("remote host. Trying again in 2 seconds", Wording.Disconnected(lost), StringComparison.Ordinal);
    });

    [Fact]
    public void Numbers_and_lists_are_as_people_say_them()
    {
        Assert.Equal(["0 rooms", "1 room", "5,445 rooms", "2 entries"], [Phrases.Count(0, "room"), Phrases.Count(1, "room"), Phrases.Count(5445, "room"), Phrases.Count(2, "entry", "entries")]);
        Assert.Equal(["", "a", "a and b", "a, b or c"], [Phrases.Join([]), Phrases.Join(["a"]), Phrases.Join(["a", "b"]), Phrases.Join(["a", "b", "c"], "or")]);
        Assert.Equal(["23.4", "23", "0", "-3.3", "1,235", "0.125"], [Phrases.Number(23.44), Phrases.Number(23), Phrases.Number(-0.04), Phrases.Number(-3.25), Phrases.Number(1234.5, 0), Phrases.Number(0.125, 3)]);
        Assert.Equal(["950", "12.4K", "1M", "3.1M", "2B"], new[] { 950, 12430, 999_990, 3_100_000, 2e9 }.Select(Phrases.Brief));
        Assert.Equal(["51%", "51.2%"], [Phrases.Percent(51.2), Phrases.Percent(51.2, 1)]);
        Assert.Equal(["23.4°C", "77°F", "23.4°C (74.1°F)"], [Phrases.Temperature(23.44), Phrases.Temperature(25, "F"), Phrases.Temperature(23.4, "both")]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_plain_connection_cut_off_before_a_reply_names_the_other_port(bool replied) => OneThread.Run(async () =>
    {
        using var server = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        server.Start();
        var config = new NetworkConfig
        {
            Name = "Net",
            Host = "127.0.0.1",
            Nick = "me",
            UseTls = false,
            Port = ((System.Net.IPEndPoint)server.LocalEndpoint).Port,
        };
        await using var t = new TestApp(config);
        await t.App.StartAsync();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        using (var client = await server.AcceptTcpClientAsync(limit.Token))
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(limit.Token) is { } line && !line.StartsWith("USER ", StringComparison.Ordinal))
            {
            }

            if (replied)
            {
                await stream.WriteAsync(":s CAP * LS :message-tags\r\n"u8.ToArray(), limit.Token);
                Assert.StartsWith("CAP REQ", await reader.ReadLineAsync(limit.Token), StringComparison.Ordinal);
            }
        }

        await t.Until(() => t.Network.LastProblem is not null, "the problem");
        Assert.Equal(!replied, t.Network.LastProblem!.Contains("This port may be for encrypted connections", StringComparison.Ordinal));
    });

    [Theory]
    [InlineData(Irc.Net.DisconnectReason.Unreachable, "Resource temporarily unavailable")]
    [InlineData(Irc.Net.DisconnectReason.Unreachable, "Name or service not known")]
    [InlineData(Irc.Net.DisconnectReason.Unreachable, "No such host is known.")]
    [InlineData(Irc.Net.DisconnectReason.Unreachable, "nodename nor servname provided, or not known")]
    [InlineData(Irc.Net.DisconnectReason.EncryptionFailed, "Cannot determine the frame size or a corrupted frame was received.")]
    public void A_connection_problem_says_what_to_look_at(Irc.Net.DisconnectReason reason, string detail)
    {
        var answer = Wording.Disconnected(new Irc.Net.DisconnectedEvent(reason, detail, null, null));
        Assert.Contains(reason == Irc.Net.DisconnectReason.Unreachable ? "There is no server by that name, or no internet"
            : "The port may be the wrong one. Encrypted connections are usually on port 6697", answer, StringComparison.Ordinal);
        Assert.EndsWith(detail, answer, StringComparison.Ordinal);
        Assert.DoesNotContain("turn off", answer, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Only_a_break_before_the_first_reply_suggests_an_encrypted_port(bool replied, bool encrypted) => OneThread.Run(async () =>
    {
        await using var t = new TestApp(new NetworkConfig { Name = "Net", Host = "irc.test", Nick = "me", UseTls = encrypted, ConnectAtStart = false });
        if (replied)
        {
            t.Network.Handle(new Irc.Session.RegisteredEvent("me"));
        }

        t.Network.Handle(new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Lost, "Unable to read data from the transport connection", null, null));
        Assert.Equal(!replied && !encrypted, t.Network.Server.Lines[^1].Text.Contains("This port may be for encrypted connections", StringComparison.Ordinal));
        Assert.Contains("Unable to read data", t.Network.Server.Lines[^1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public void A_refused_connection_is_not_a_missing_server() =>
        Assert.Equal("Couldn't reach the server: Connection refused",
            Wording.Disconnected(new Irc.Net.DisconnectedEvent(Irc.Net.DisconnectReason.Unreachable, "Connection refused", null, null)));

    [Fact]
    public void Sizes_and_times_have_the_style_that_is_wanted()
    {
        Assert.Equal(["1 byte", "1.5 KB", "1 MB", "1.8 TB"], new[] { 1, 1500, 999_990, 1.8e12 }.Select(b => Phrases.Size(b)));
        Assert.Equal(["1,000 bytes", "32 GB", "32 GiB"], [Phrases.Size(1000, SizeStyle.Windows), Phrases.Size(32d * (1 << 30), SizeStyle.Windows), Phrases.Size(32d * (1 << 30), SizeStyle.Binary, 0)]);
        var time = new TimeSpan(2, 3, 4, 5);
        Assert.Equal(["2 days and 3 hours", "2d 3h", "2d 3h 4m 5s", "51:04:05"], Enum.GetValues<DurationStyle>().Select(s => Phrases.Duration(time, s)));
        Assert.Equal(["1 minute", "1m", "1m 0s", "1:00"], Enum.GetValues<DurationStyle>().Select(s => Phrases.Duration(TimeSpan.FromMinutes(1), s)));
        Assert.Equal(["0 seconds", "0s", "0s", "0:00"], Enum.GetValues<DurationStyle>().Select(s => Phrases.Duration(TimeSpan.Zero, s)));
        Assert.Equal(["just now", "1 minute ago", "3 hours ago", "2 days ago"], new[] { 0.5, 1, 185, 3000 }.Select(m => Phrases.Ago(TimeSpan.FromMinutes(m))));
    }

    [Theory]
    [InlineData("a song", "a song")]
    [InlineData("\u0002bold\u000F \u000304,01red\u0003 \u0016turned\u0016 \u001Dslanted \u0004ff0000hex", "bold red turned slanted hex")]
    [InlineData("one\ttwo\r\nthree\u0085four\u2028five\n\n\nsix", "one two three four five six")]
    [InlineData("a\u202Egnos\u202C \u2067b\u2069", "agnos b")]
    [InlineData("\uFEFFc\u200Ba\u2060t", "cat")]
    [InlineData("a\0b\u0001c\u001Bd\u007Fe\u009Bf", "abcdef")]
    [InlineData("\u0003\u00004,5x", "4,5x")]
    [InlineData("\u0003\u202E\u00034x\u0003", "x")]
    [InlineData("\U0001F469\u200D\U0001F33E e\u0301 \u05D0\u200F", "\U0001F469\u200D\U0001F33E e\u0301 \u05D0\u200F")]
    [InlineData("", "")]
    public void Texts_from_elsewhere_become_plain(string text, string expected) => Assert.Equal(expected, Phrases.Plain(text));

    [Theory]
    [InlineData(5, "miles", "km", "8.05 kilometers")]
    [InlineData(72, "°F", "c", "22.22 degrees Celsius")]
    [InlineData(-40, "degrees Celsius", "fahrenheit", "-40 degrees Fahrenheit")]
    [InlineData(1, "kg", "lbs", "2.2 pounds")]
    [InlineData(1, "mm", "miles", "0.000000621 miles")]
    [InlineData(100, "km/h", "mph", "62.14 miles an hour")]
    [InlineData(1, "imperial pint", "ml", "568.26 milliliters")]
    public void Units_become_each_other(double value, string from, string to, string said) => Assert.Equal(said, Units.Say(Units.Convert(value, from, to)!.Value, Units.Find(to)!));

    [Fact]
    public void Only_what_can_be_is_converted()
    {
        Assert.Null(Units.Convert(1, "miles", "kg"));
        Assert.Null(Units.Convert(1, "bananas", "kg"));
        Assert.Null(Units.Convert(-1, "miles", "km"));
        Assert.Null(Units.Convert(-300, "c", "f"));
        Assert.Null(Units.Convert(double.NaN, "c", "f"));
        Assert.All(Units.All, u => Assert.Equal(u.Kind, Units.Find(u.Usual)?.Kind));

        // No name is for two of them.
        var names = Units.All.SelectMany(u => u.Others.Distinct()).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }
}
