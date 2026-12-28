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

public sealed class PasteGuardTests
{
    private static string Lines(int count) => string.Join('\n', Enumerable.Range(1, count).Select(i => $"line {i}"));

    [Fact]
    public void Asks_by_how_many_messages_it_makes() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var here = t.Network.OpenChat("ann");
        Assert.Null(PasteGuard.Asks(here, Lines(4)));
        Assert.Equal(5, PasteGuard.Asks(here, Lines(5)));

        // Blank lines aren't sent, and one long line is many messages.
        Assert.Null(PasteGuard.Asks(here, "a\n\n\n\n\n\nb\n"));
        Assert.True(PasteGuard.Asks(here, string.Join(' ', Enumerable.Repeat("meow", 700))) >= 8);
        Assert.Equal(6, PasteGuard.Asks(here, "/me " + Lines(6)));
        t.App.Preferences.PasteAsksFrom = 0;
        Assert.Null(PasteGuard.Asks(here, Lines(500)));
    });

    [Fact]
    public void Tells_how_long_it_takes()
    {
        var pieces = Lines(40).Split('\n');
        Assert.InRange(PasteGuard.Wait(Irc.Net.SendPace.Usual, pieces).TotalSeconds, 75, 90);
        Assert.Equal(TimeSpan.Zero, PasteGuard.Wait(Irc.Net.SendPace.Usual, pieces[..4]));
        Assert.Equal(TimeSpan.Zero, PasteGuard.Wait(Irc.Net.SendPace.None, pieces));
    }

    [Fact]
    public void Offers_only_what_makes_sense() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config()) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await t.Until(() => t.Network.IsConnected, "connected");
        var here = t.Network.OpenChat("ann");
        PasteChoice[] Of(string text) => [.. PasteGuard.Choices(here, text).Select(c => c.Choice)];
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
        Assert.Equal([PasteChoice.AsItIs], Of(new string('a', 3000)));
        Assert.Equal("Send it as 5 messages", PasteGuard.Choices(here, Lines(5))[^1].Text);
        Assert.Equal("Send 40 messages to ann", PasteGuard.Question(here, Lines(40), 40));

        t.App.Preferences.UploadSite = "https://files.example/up";
        Assert.Equal([PasteChoice.Upload, PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
        Assert.Equal("Upload it to files.example as a text file, and send the link", PasteGuard.Choices(here, Lines(5))[0].Text);
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of("/me " + Lines(5)));

        // The file would be there without the encryption.
        Assert.True(Commands.SetKey(t.Network, "ann", "correct-horse"));
        Assert.Equal([PasteChoice.InOneLine, PasteChoice.AsItIs], Of(Lines(5)));
    });
}
