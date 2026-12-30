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
using AppleCat.Irc.Session;

namespace AppleCat.Core.Tests;

/// <summary>Title bars, pictures behind messages, buttons on messages and pictures that move.</summary>
public sealed class WindowLookTests
{
    private static double Enough(Preferences p) => p.HasHighContrast ? ReadableColors.Strong : ReadableColors.Enough;

    /// <summary>Light and dark, the strong ones, every color theme, and backgrounds that people could choose.</summary>
    private static IEnumerable<Preferences> Looks()
    {
        foreach (var isStrong in new[] { false, true })
        {
            foreach (var theme in new[] { ThemeChoice.Light, ThemeChoice.Dark })
            {
                yield return new() { Theme = theme, HasHighContrast = isStrong };
            }

            foreach (var theme in ColorThemes.Own)
            {
                yield return new() { ColorTheme = theme, HasHighContrast = isStrong };
            }

            foreach (var back in new[] { "#777777", "#8C5A2B", "#FFB6C1", "#400060", "#0000FF", "#767676", "#FFFFFF" })
            {
                yield return new() { Colors = new() { ["background"] = back }, HasHighContrast = isStrong };
            }
        }
    }

    [Fact]
    public void Messages_can_be_read_on_any_picture()
    {
        var random = new Random(5);
        foreach (var preferences in Looks())
        {
            var (colors, enough) = (WindowColors.Of(preferences, false), Enough(preferences));

            // Whatever can be in a message was fitted to the selection.
            Rgb[] texts = [colors.Text, colors.Dim, .. ChatColors.All.Select(c => ChatColors.Of(preferences, c, colors.IsDark, colors.Selected)),
                .. Enumerable.Range(0, 100).Select(i => ReadableColors.ForNick($"nick{i}", colors.Selected, enough)),
                .. Enumerable.Range(0, 99).Select(i => ReadableColors.On(colors.Selected, Rgb.From(i * 169_000), enough))];

            // Some themes can't have every color at the full contrast. A picture takes nothing from those.
            var least = texts.Distinct().ToDictionary(t => t, t => Math.Min(enough, Math.Min(ReadableColors.Contrast(t, colors.Back), ReadableColors.Contrast(t, colors.Selected))));
            foreach (var (dark, light) in new[] { (Rgb.Black, Rgb.White), (Rgb.Black, Rgb.From(0x303030)), (Rgb.From(0xD0D0D0), Rgb.White), (Rgb.From(0x204060), Rgb.From(0x80A0F0)) })
            {
                var percent = Backdrop.PercentOf(100, colors, enough, dark, light);
                byte Any(byte from, byte to) => (byte)random.Next(from, to + 1);
                var pixels = Enumerable.Range(0, 300).SelectMany(i => i == 0 ? new[] { dark.B, dark.G, dark.R, (byte)255 } : i == 1 ? [light.B, light.G, light.R, 255]
                    : [Any(dark.B, light.B), Any(dark.G, light.G), Any(dark.R, light.R), (byte)(i % 3 == 0 ? random.Next(256) : 255)]).ToArray();
                Assert.Equal((dark, light), Backdrop.RangeOf(pixels));
                Backdrop.Mix(pixels, colors.Back, percent);
                foreach (var spot in pixels.Chunk(4).Select(p => (Color: new Rgb(p[2], p[1], p[0]), Alpha: p[3])).Distinct())
                {
                    Assert.Equal(255, spot.Alpha);
                    var worst = texts.MinBy(t => ReadableColors.Contrast(t, spot.Color) - least[t]);
                    Assert.True(ReadableColors.Contrast(worst, spot.Color) >= least[worst] - 0.001, $"{worst} on {spot.Color} has {ReadableColors.Contrast(worst, spot.Color):F2} at {percent}%, with the background {colors.Back}");
                }
            }
        }
    }

    [Fact]
    public void A_picture_is_as_strong_as_wanted_where_that_can_be_read()
    {
        // The usual themes leave room for the harshest picture, and a calm one can be much stronger.
        int Most(WindowColors colors, double enough, Rgb dark, Rgb light, int wanted = 100) => Backdrop.PercentOf(wanted, colors, enough, dark, light);
        Assert.InRange(Most(WindowColors.Light, 4.5, Rgb.Black, Rgb.White), 8, 20);
        Assert.InRange(Most(WindowColors.Dark, 4.5, Rgb.Black, Rgb.White), 12, 30);
        Assert.InRange(Most(WindowColors.StrongDark, 7, Rgb.Black, Rgb.White), 10, 40);
        Assert.Equal(100, Most(WindowColors.Dark, 4.5, Rgb.Black, Rgb.From(0x202020)));
        Assert.Equal(5, Most(WindowColors.Light, 4.5, Rgb.Black, Rgb.White, wanted: 5));
        Assert.Equal(0, Most(WindowColors.Light, 4.5, Rgb.Black, Rgb.White, wanted: 0));

        byte[] pixels = [10, 20, 30, 255, 10, 20, 30, 0];
        Backdrop.Mix(pixels, Rgb.From(0x646464), 50);
        Assert.Equal([55, 60, 65, 255, 100, 100, 100, 255], pixels);
    }

    [Fact]
    public void The_title_bar_and_the_window_follow_the_system_in_a_contrast_theme()
    {
        var preferences = new Preferences { WindowOpacity = 70 };
        var colors = WindowColors.Dark;
        Assert.Equal(new TitleBarColors(true, colors.Back, colors.Text, colors.Line), TitleBarColors.Of(preferences, colors, isContrast: false));
        Assert.Null(TitleBarColors.Of(preferences, colors, isContrast: true));
        Assert.Null(TitleBarColors.Of(new() { ColorsTitleBar = false }, colors, isContrast: false));
        Assert.Equal((70, 100), (WindowOpacity.Of(preferences, false), WindowOpacity.Of(preferences, true)));

        // A file edited by hand.
        Assert.Equal(WindowOpacity.Least, WindowOpacity.Of(new() { WindowOpacity = 3 }, false));
        foreach (var look in Looks())
        {
            var its = TitleBarColors.Of(look, WindowColors.Of(look, false), isContrast: false)!.Value;
            Assert.True(ReadableColors.Contrast(its.Text, its.Back) >= ReadableColors.Enough);
        }
    }

    private sealed class Reader : IClientActions
    {
        public IReadOnlyList<ClientAction> Actions => [];

        public string Input { get; set; } = "";

        public string? Bind(string action, string? keys) => null;

        public Task<string?> CheckBackgroundAsync(string path) => Task.FromResult<string?>(Path.GetExtension(path) == ".txt" ? "That file can't be read as a picture" : null);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("chanset")]
    public void The_program_checks_the_background_picture_for_a_command_too(string command) => OneThread.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("applecat-background");
        try
        {
            await using var t = new TestApp();
            t.App.Client = new Reader();
            var here = t.App.Current = t.Network.Open("#cats", ConversationKind.Channel);
            var path = Path.Combine(folder.FullName, "notes.txt");
            await File.WriteAllTextAsync(path, "tea", TestContext.Current.CancellationToken);
            Assert.False(await Commands.TypedAsync(t.App, here, $"/{command} background_picture {path}"));
            Assert.Equal("That file can't be read as a picture", here.Lines[^1].Text);
            Assert.Empty(here.BackgroundPicture);
            Assert.False(here.HasOwnBackground);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    [Fact]
    public void All_of_it_can_be_set_by_command() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var where = t.Network.Open("#cats", ConversationKind.Channel);
        async Task<string> Say(string line)
        {
            await Commands.TypedAsync(t.App, where, line);
            return where.Lines[^1].Text;
        }

        var p = t.App.Preferences;
        Assert.Equal((true, true, "", 100, Motion.Never), (p.ColorsTitleBar, p.HasMessageButtons, p.BackgroundPicture, p.WindowOpacity, p.Animations));
        var changes = 0;
        t.App.PreferencesChanged += () => changes++;
        await Say("/set color_title_bar off");
        await Say("/set message_buttons off");
        await Say("/set window_font Verdana");
        await Say("/set window_opacity 80");
        await Say("/set animations hover");
        await Say("/set background_strength 30");
        Assert.Equal((false, false, "Verdana", 80, Motion.Hover, 30, 6), (p.ColorsTitleBar, p.HasMessageButtons, p.WindowFont, p.WindowOpacity, p.Animations, p.BackgroundStrength, changes));
        Assert.Contains("from 40 to 100", await Say("/set window_opacity 20"), StringComparison.Ordinal);
        Assert.Contains("There is no file", await Say("/set background_picture no such cat.png"), StringComparison.Ordinal);

        var file = Path.GetTempFileName();
        try
        {
            await Say("/set background_picture " + file);
            Assert.Equal((file, file), (p.BackgroundPicture, where.BackgroundPicture));

            // A conversation can have another, or none, and go back to the one for all.
            List<string?> told = [];
            where.PropertyChanged += (_, e) => told.Add(e.PropertyName);
            await Say("/chanset background_picture none");
            Assert.Equal(("", true), (where.BackgroundPicture, where.HasOwnBackground));
            Assert.Contains(nameof(Conversation.BackgroundPicture), told);
            await Say("/chanset background_picture default");
            Assert.Equal((file, false), (where.BackgroundPicture, where.HasOwnBackground));
            await Say("/set background_picture " + file + "-gone");
            Assert.Equal(file, p.BackgroundPicture);
            await Say("/set -default -section effects");
            Assert.Equal(("", 15, 100, Motion.Never), (p.BackgroundPicture, p.BackgroundStrength, p.WindowOpacity, p.Animations));
        }
        finally
        {
            File.Delete(file);
        }
    });

    [Fact]
    public void Buttons_are_only_there_for_what_can_be_done() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var channel = t.Network.Open("#cats", ConversationKind.Channel);
        ChatLine Line(LineKind kind) => new(t.App.Wording) { Time = DateTimeOffset.UtcNow, Kind = kind, Sender = "ann", Text = "hi", MessageId = "1" };
        var deleted = Line(LineKind.Message);
        deleted.Delete();

        // Not connected, so nothing says that reactions work. A reply names the person where the server can't mark it.
        Assert.Equal([MessageButton.Reply, MessageButton.Copy, MessageButton.More], MessageButtons.For(channel, Line(LineKind.Message)));
        Assert.Equal([MessageButton.Copy, MessageButton.More], MessageButtons.For(t.Network.Server, Line(LineKind.Message)));
        Assert.Equal([MessageButton.Copy, MessageButton.More], MessageButtons.For(channel, deleted));
        Assert.Equal([MessageButton.Copy, MessageButton.More], MessageButtons.For(channel, Line(LineKind.Traffic)));
        Assert.Empty(MessageButtons.For(channel, Line(LineKind.Day)));
    });

    /// <summary>A GIF without what is in its frames, which nobody looks at here.</summary>
    internal static byte[] Gif(int width, int height, params (int Left, int Top, int Width, int Height, int Time, int End)[] frames)
    {
        static byte[] Two(int number) => [(byte)number, (byte)(number >> 8)];
        return [.. "GIF89a"u8, .. Two(width), .. Two(height), 0x80, 0, 0, 0, 0, 0, 255, 255, 255,
            .. frames.SelectMany(f => (byte[])[0x21, 0xF9, 4, (byte)(f.End << 2), .. Two(f.Time), 0, 0, 0x2C, .. Two(f.Left), .. Two(f.Top), .. Two(f.Width), .. Two(f.Height), 0, 2, 2, 0x4C, 1, 0]), 0x3B];
    }

    [Fact]
    public void The_frames_of_a_moving_picture_are_known()
    {
        var picture = MovingPicture.Read(Gif(40, 30, (0, 0, 40, 30, 20, 1), (5, 6, 7, 8, 0, 2), (1, 1, 2, 2, 7, 3)))!;
        Assert.Equal((40, 30), (picture.Width, picture.Height));
        const int Each = 8 + 10 + 5;
        Assert.Equal([new(0, 0, 40, 30, TimeSpan.FromMilliseconds(200), FrameEnd.Stays, 19, Each), new(5, 6, 7, 8, TimeSpan.FromMilliseconds(100), FrameEnd.Clears, 19 + Each, Each),
            new(1, 1, 2, 2, TimeSpan.FromMilliseconds(70), FrameEnd.GoesBack, 19 + (2 * Each), Each)], picture.Frames);

        // Each can be read by itself.
        var file = Gif(40, 30, (0, 0, 40, 30, 20, 1), (5, 6, 7, 8, 0, 2));
        Assert.Equal(Gif(40, 30, (5, 6, 7, 8, 0, 2)), MovingPicture.Read(file)!.FileOf(file, 1));

        // Large ones are slower, so that they don't keep the computer busy.
        Assert.True(MovingPicture.Read(Gif(1400, 1400, (0, 0, 1400, 1400, 3, 1), (0, 0, 1, 1, 3, 1)))!.Frames[1].Time >= TimeSpan.FromMilliseconds(70));
    }

    [Fact]
    public void Files_that_are_not_in_order_do_not_move()
    {
        (int, int, int, int, int, int) whole = (0, 0, 40, 30, 10, 1);
        Assert.Null(MovingPicture.Read([]));
        Assert.Null(MovingPicture.Read("GIF89a"u8));
        Assert.Null(MovingPicture.Read(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }));
        Assert.Null(MovingPicture.Read(Gif(40, 30, whole)));
        Assert.Null(MovingPicture.Read(Gif(0, 30, whole, whole)));
        Assert.Null(MovingPicture.Read(Gif(60_000, 60_000, (0, 0, 60_000, 60_000, 10, 1), whole)));
        Assert.Null(MovingPicture.Read(Gif(40, 30, whole, (30, 0, 20, 5, 10, 1))));
        Assert.Null(MovingPicture.Read(Gif(40, 30, whole, (0, 0, 0, 5, 10, 1))));
        Assert.Null(MovingPicture.Read(Gif(40, 30, (5, 5, 5, 5, 10, 1), whole)));
        Assert.NotNull(MovingPicture.Read(Gif(40, 30, [.. Enumerable.Repeat(whole, 1000)])));
        Assert.Null(MovingPicture.Read(Gif(40, 30, [.. Enumerable.Repeat(whole, 1001)])));

        // Cut off or changed anywhere, it is read without trouble.
        var file = Gif(40, 30, whole, whole, whole);
        for (var length = 0; length < file.Length; length++)
        {
            Assert.InRange(MovingPicture.Read(file.AsSpan(0, length))?.Frames.Length ?? 0, 0, 3);
        }

        var random = new Random(7);
        for (var i = 0; i < 20_000; i++)
        {
            var changed = (byte[])file.Clone();
            changed[random.Next(6, file.Length)] = (byte)random.Next(256);
            changed[random.Next(6, file.Length)] = (byte)random.Next(256);
            _ = MovingPicture.Read(changed);
        }
    }

    [Fact]
    public void Only_the_first_picture_of_a_file_is_read()
    {
        static ReadOnlyMemory<byte> First(byte[] file) => MovingPicture.FirstOnly(file);
        (int, int, int, int, int, int) whole = (0, 0, 40, 30, 10, 1);
        var one = Gif(40, 30, whole);
        Assert.Equal(one, First(Gif(40, 30, [.. Enumerable.Repeat(whole, 50_000)])).ToArray());
        Assert.Equal(one, First(one).ToArray());

        // One that was cut off has nothing after it. One with something else in it could have anything.
        Assert.Equal(one.Length - 4, First(one[..^4]).Length);
        Assert.True(First([.. one[..19], 0, .. one[19..]]).IsEmpty);
        Assert.True(First([.. "II*\0"u8, 8, 0, 0, 0]).IsEmpty);
        Assert.False(First([0, 0, 1, 0, 3, 0, 1, 1]).IsEmpty);
        Assert.True(First([0, 0, 1, 0, 0, 9, 1, 1]).IsEmpty);
        byte[] Web(int parts) => [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBP"u8, .. Enumerable.Repeat((byte[])[.. "ANMF"u8, 1, 0, 0, 0, 7, 0], parts).SelectMany(p => p)];
        Assert.False(First(Web(20)).IsEmpty);
        Assert.True(First(Web(2000)).IsEmpty);
        Assert.Equal(3, First([1, 2, 3]).Length);
        Assert.True(First([]).IsEmpty);
    }

    [Fact]
    public void Frames_are_put_on_each_other()
    {
        var picture = MovingPicture.Read(Gif(3, 1, (0, 0, 3, 1, 50, 1), (0, 0, 1, 1, 50, 2), (1, 0, 1, 1, 50, 3), (2, 0, 1, 1, 50, 1)))!;
        var canvas = new MovingCanvas(picture);
        static byte[] Of(params byte[] values) => [.. values.SelectMany(v => new[] { v, v, v, (byte)(v == 0 ? 0 : 255) })];
        byte[] Now() => [.. canvas.Pixels.ToArray().Chunk(4).Select(p => p[0])];
        canvas.Draw(Of(10, 11, 12));
        Assert.Equal([10, 11, 12], Now());
        canvas.Draw(Of(20));
        Assert.Equal([20, 11, 12], Now());

        // The one before leaves nothing behind.
        canvas.Draw(Of(30));
        Assert.Equal([0, 30, 12], Now());

        // And this one is taken back.
        canvas.Draw(Of(40));
        Assert.Equal([0, 11, 40], Now());
        Assert.Equal(0, canvas.Next);
        canvas.Draw(Of(10, 0, 12));
        Assert.Equal([10, 0, 12], Now());
        Assert.Throws<ArgumentException>(() => canvas.Draw(Of(1, 2)));
    }

    [Fact]
    public void Nothing_flashes_more_than_three_times_in_a_second()
    {
        var picture = MovingPicture.Read(Gif(100, 100, (0, 0, 100, 100, 3, 1), (0, 0, 100, 100, 3, 1), (0, 0, 100, 100, 3, 1), (0, 0, 10, 10, 3, 1)))!;
        var canvas = new MovingCanvas(picture);
        static byte[] All(byte value, int pixels) => [.. Enumerable.Repeat(new[] { value, value, value, (byte)255 }, pixels).SelectMany(p => p)];
        Assert.Equal(30, canvas.Draw(All(255, 10_000)).TotalMilliseconds);
        Assert.InRange(canvas.Draw(All(0, 10_000)).TotalMilliseconds, 166, 200);
        Assert.InRange(canvas.Draw(All(255, 10_000)).TotalMilliseconds, 166, 200);

        // A small spot is no flash.
        Assert.Equal(30, canvas.Draw(All(0, 100)).TotalMilliseconds);
    }

    [Theory]
    [InlineData(Motion.Never, false, true, true, 0, false)]
    [InlineData(Motion.Hover, false, false, false, 0, false)]
    [InlineData(Motion.Hover, false, true, false, 60, true)]
    [InlineData(Motion.Hover, false, false, true, 1, true)]
    [InlineData(Motion.Hover, false, false, true, 5, false)]
    [InlineData(Motion.Always, false, false, false, 1, true)]
    [InlineData(Motion.Always, false, false, false, 5, false)]
    [InlineData(Motion.Always, true, true, true, 0, false)]
    public void Pictures_move_for_a_few_seconds_or_while_pointed_at(Motion choice, bool isStill, bool isPointedAt, bool isSelected, int seconds, bool expected) =>
        Assert.Equal(expected, MovingPicture.Moves(choice, isStill, isPointedAt, isSelected, TimeSpan.FromSeconds(seconds)));
}
