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

/// <summary>What is there for people who see, hear or type in other ways.</summary>
public sealed class AccessTests
{
    [Theory]
    [InlineData("HELLO THERE", true)]
    [InlineData("HI ALL", true)]
    [InlineData("BRB", false)]
    [InlineData("Hello", false)]
    [InlineData("12345 !!!!!", false)]
    [InlineData("/JOIN #CHANNEL", false)]
    [InlineData("//HELLO", true)]
    [InlineData("こんにちは", false)]
    public void Knows_a_message_in_capitals(string text, bool isShouted) => Assert.Equal(isShouted, Commands.IsShouted(text));

    [Fact]
    public void Asks_about_caps_lock_once_a_message_in_capitals_is_sent() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "joined");
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "HELLO THERE"));
        Assert.Contains(t.Listener.Take(), s => s.Contains("Is Caps Lock on?", StringComparison.Ordinal));
        t.App.Preferences.ChecksCapsLock = false;
        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "HELLO AGAIN"));
        Assert.DoesNotContain(t.Listener.Take(), s => s.Contains("Is Caps Lock on?", StringComparison.Ordinal));
    });

    [Fact]
    public void A_nick_keeps_its_shape_and_nicks_have_different_ones()
    {
        Assert.Equal(ReadableColors.ShapeOf("Ann"), ReadableColors.ShapeOf("ann"));
        Assert.True(Enumerable.Range(0, 200).Select(i => ReadableColors.ShapeOf($"nick{i}")).Distinct().Count() > 12);
    }

    [Fact]
    public void High_contrast_reaches_seven_to_one_for_every_color()
    {
        var preferences = new Preferences { HasHighContrast = true };
        foreach (var (isDark, back) in new[] { (true, Rgb.Black), (false, Rgb.White), (true, Rgb.From(0x003A75)), (false, Rgb.From(0xFFE680)) })
        {
            Assert.All(ChatColors.All, c => Assert.True(ReadableColors.Contrast(ChatColors.Of(preferences, c, isDark, back), back) >= 6.95, $"{c.Name} on {back}"));
            Assert.All(Enumerable.Range(0, 100), i => Assert.True(ReadableColors.Contrast(ReadableColors.ForNick($"n{i}", back, ReadableColors.Strong), back) >= 6.95));
        }
    }
}
