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

using AppleCat.Core;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Colors that the user gives to people and networks, and those of conversations with something new.</summary>
public sealed class PeopleColorTests
{
    /// <summary>How people see a color who have no cones for red, or none for green, from the usual tables for it.</summary>
    private static readonly double[][] _eyes =
    [
        [1, 0, 0, 0, 1, 0, 0, 0, 1],
        [0.152286, 1.052583, -0.204868, 0.114503, 0.786281, 0.099216, -0.003882, -0.048116, 1.051998],
        [0.367322, 0.860646, -0.227968, 0.280085, 0.672501, 0.047413, -0.011820, 0.042940, 0.968881],
    ];

    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.App.Current ?? t.Network.Server, text);

    private static MessageEvent Said(string nick, string where, string text) => new()
    {
        Conversation = where,
        Sender = new(nick, "user", "host.test"),
        Text = text,
        Kind = MessageKind.Message,
        Time = DateTimeOffset.UtcNow,
    };

    [Fact]
    public void A_nick_has_the_color_that_it_was_given() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var told = 0;
        t.App.ColorsChanged += _ => told++;
        Assert.True(await Type(t, "/nick_color"));
        Assert.StartsWith("No nick has a color of its own", t.App.Announcer.Last, StringComparison.Ordinal);
        Assert.True(await Type(t, "/nick_color ann[] Purple"));
        Assert.Equal("ann[]: purple", t.App.Announcer.Last);
        Assert.Equal(1, told);
        var purple = Rgb.From(0x800080);
        Assert.Equal(purple, t.Network.ColorOf("ann[]"));
        Assert.Equal(purple, t.Network.ColorOf("ANN[]"));
        Assert.Null(t.Network.ColorOf("bob"));

        // It counts with colors for nicks off too, and can be read.
        var p = new Preferences { ColorsNicks = false };
        Assert.Null(NickColors.Of(t.Network, "bob", false, p, Rgb.White));
        Assert.Equal(purple, NickColors.Of(t.Network, "Ann[]", false, p, Rgb.White));
        Assert.True(ReadableColors.Contrast(NickColors.Of(t.Network, "ann[]", false, p, Rgb.Black)!.Value, Rgb.Black) >= ReadableColors.Enough);
        p.ColorsNicks = true;
        Assert.Equal(ReadableColors.ForNick("bob", Rgb.White), NickColors.Of(t.Network, "bob", false, p, Rgb.White));
        Assert.Null(NickColors.Of(t.Network, "bob", true, p, Rgb.White));
        Assert.NotNull(NickColors.Of(null, "bob", false, p, Rgb.White));

        Assert.True(await Type(t, "/nick_color bob dark blue"));
        Assert.True(await Type(t, "/nick_color carol ff8800"));
        Assert.Equal(["ann[]: purple", "bob: darkblue", "carol: #FF8800"], t.Network.Config.NickColors.Select(c => c.ToString()));
        Assert.True(await Type(t, "/nick_color ANN[]"));
        Assert.Equal("ANN[]: purple", t.App.Announcer.Last);
        Assert.False(await Type(t, "/nick_color bob nothing_like_it"));
        Assert.False(await Type(t, "/nick_color -network Nowhere bob red"));
        Assert.True(await Type(t, "/nick_color ANN[] default"));
        Assert.Null(t.Network.ColorOf("ann[]"));
        Assert.Equal(["bob", "carol"], t.Network.Config.Copy().NickColors.Select(c => c.Nick));
    });

    [Fact]
    public void Names_are_compared_as_the_network_does() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Null(t.Network.SetNickColor("ann[1]", "purple"));
        Assert.Equal(t.Network.Names.Equals("ann[1]", "ANN{1}"), t.Network.ColorOf("ANN{1}") is not null);
        Assert.Null(t.Network.SetNickColor("ANN{1}", "red"));
        Assert.Equal(t.Network.Names.Equals("ann[1]", "ANN{1}") ? 1 : 2, t.Network.Config.NickColors.Count);
    });

    [Fact]
    public void A_color_stays_with_the_nick_as_ignoring_and_sounds_do() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Null(t.Network.SetNickColor("ann", "purple"));
        t.Network.SetIgnored("ann", true);
        t.Network.Handle(new NickChangedEvent("ann", "ann_away", [], false));
        Assert.False(t.Network.HasIgnored("ann_away"));
        Assert.Null(t.Network.ColorOf("ann_away"));
        Assert.True(t.Network.HasIgnored("ann"));
        Assert.NotNull(t.Network.ColorOf("ann"));
    });

    [Fact]
    public void The_settings_of_a_network_have_the_colors() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var told = 0;
        t.App.ColorsChanged += _ => told++;
        Assert.Null(t.Network.Color);
        Assert.True(await Type(t, "/network set color Blue"));
        Assert.Equal(Rgb.From(0x0000FF), t.Network.Color);
        Assert.Equal("blue", t.Network.Config.Color);
        Assert.Equal(1, told);
        Assert.False(await Type(t, "/network set color bluish"));
        Assert.True(await Type(t, $"/network modify -color #00aa00 {t.Network.Title}"));
        Assert.Equal("#00AA00", t.Network.Config.Color);
        Assert.True(await Type(t, $"/network modify -color none {t.Network.Title}"));
        Assert.Null(t.Network.Color);
        Assert.True(await Type(t, "/network set person_colors ann = purple; bob = #ff8800"));
        Assert.Equal(["ann = purple", "bob = #FF8800"], NickColors.Write(t.Network.Config.NickColors));
        Assert.False(await Type(t, "/network set person_colors ann purple"));
        Assert.True(await Type(t, "/network set color gold"));
        foreach (var colors in new[] { WindowColors.Light, WindowColors.Dark, WindowColors.StrongLight, WindowColors.StrongDark })
        {
            var mark = t.Network.MarkOn(colors)!.Value;
            Assert.True(ReadableColors.Contrast(mark, colors.Back) >= ReadableColors.Mark);
            Assert.True(ReadableColors.Contrast(mark, colors.Selected) >= ReadableColors.Mark);
        }
    });

    [Fact]
    public void Activity_is_what_matters_most_of_what_is_unread() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        t.App.Current = t.Network.Server;
        Assert.Equal(ActivityKind.None, cats.Activity);
        t.Network.Handle(Said("ann", "#cats", "hello"));
        Assert.Equal(ActivityKind.Message, cats.Activity);
        t.Network.Handle(Said("ann", "#cats", $"{t.Network.Nick}: hello"));
        Assert.Equal(ActivityKind.Mention, cats.Activity);
        t.Network.Handle(Said("ann", "#cats", "never mind"));
        Assert.Equal(ActivityKind.Mention, cats.Activity);

        // A muted one has none, and what it had comes back with its sounds.
        cats.IsMuted = true;
        Assert.Equal(ActivityKind.None, cats.Activity);
        cats.IsMuted = false;
        Assert.Equal(ActivityKind.Mention, cats.Activity);
        cats.MarkAllRead();
        Assert.Equal(ActivityKind.None, cats.Activity);

        var chat = t.Network.OpenChat("ann");
        t.App.Current = t.Network.Server;
        t.Network.Handle(Said("ann", "ann", "psst"));
        Assert.Equal((1, ActivityKind.Private), (chat.Unread, chat.Activity));

        // Lines of a level that doesn't count as unread aren't activity either.
        t.App.Preferences.ActivityLevels = Levels.Msgs | Levels.Hilight;
        t.Network.Handle(Said("ann", "#cats", "hello"));
        Assert.Equal(ActivityKind.None, cats.Activity);
    });

    [Fact]
    public void Activity_colors_can_be_read_and_told_apart_by_everyone()
    {
        ActivityKind[] kinds = [ActivityKind.Message, ActivityKind.Private, ActivityKind.Mention];
        foreach (var theme in ColorThemes.Own.Append(null))
        {
            foreach (var (choice, isStrong) in new[] { (ThemeChoice.Light, false), (ThemeChoice.Dark, false), (ThemeChoice.Light, true), (ThemeChoice.Dark, true) })
            {
                var p = new Preferences { Theme = choice, HasHighContrast = isStrong, ColorTheme = theme };
                var c = WindowColors.Of(p, isSystemDark: false);
                var enough = isStrong ? ReadableColors.Strong : ReadableColors.Enough;
                var all = kinds.Select(k => ChatColors.OfActivity(p, k, c)!.Value).ToList();
                Assert.All(all, a => Assert.True(ReadableColors.Contrast(a, c.Back) >= enough && ReadableColors.Contrast(a, c.Selected) >= enough, $"{theme?.Name} {choice} {isStrong} {a}"));
                if (theme is not null)
                {
                    continue;
                }

                foreach (var eyes in _eyes)
                {
                    var seen = all.Append(c.Text).Select(a => Seen(a, eyes)).ToList();
                    for (var i = 0; i < seen.Count; i++)
                    {
                        for (var j = i + 1; j < seen.Count; j++)
                        {
                            Assert.True(Math.Sqrt(seen[i].Zip(seen[j], (a, b) => (a - b) * (a - b)).Sum()) > 20, $"{choice} {isStrong}: {i} and {j}");
                        }
                    }
                }
            }
        }

        Assert.Null(ChatColors.OfActivity(new(), ActivityKind.None, WindowColors.Light));
        Assert.Null(ChatColors.OfActivity(new() { ColorsActivity = false }, ActivityKind.Mention, WindowColors.Light));
    }

    /// <summary>A color as those eyes see it, in numbers whose distances are about how different colors look (CIE 1976).</summary>
    private static double[] Seen(Rgb color, double[] eyes)
    {
        static double Linear(byte value) => value / 255.0 is var part && part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        static double Root(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16 / 116.0);
        double[] its = [Linear(color.R), Linear(color.G), Linear(color.B)];
        var s = Enumerable.Range(0, 3).Select(r => Math.Clamp(its.Select((v, i) => v * eyes[(r * 3) + i]).Sum(), 0, 1)).ToArray();
        var x = Root(((0.4124 * s[0]) + (0.3576 * s[1]) + (0.1805 * s[2])) / 0.95047);
        var y = Root((0.2126 * s[0]) + (0.7152 * s[1]) + (0.0722 * s[2]));
        var z = Root(((0.0193 * s[0]) + (0.1192 * s[1]) + (0.9505 * s[2])) / 1.08883);
        return [(116 * y) - 16, 500 * (x - y), 200 * (y - z)];
    }
}
