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

using System.Buffers.Binary;
using System.Collections.Immutable;

namespace AppleCat.Core;

/// <summary>What becomes of a frame before the next one is drawn.</summary>
public enum FrameEnd
{
    Stays,

    /// <summary>Its place is empty again.</summary>
    Clears,

    /// <summary>What was there before it comes back.</summary>
    GoesBack,
}

/// <summary>One picture of several, which can be smaller than the whole.</summary>
/// <param name="Time">How long it is shown.</param>
/// <param name="From">Where it begins in the file, and <paramref name="Length"/> how much of the file it is.</param>
public readonly record struct PictureFrame(int Left, int Top, int Width, int Height, TimeSpan Time, FrameEnd End, int From, int Length);

/// <summary>
/// The frames of a GIF: where each goes and how long it is shown, but not what is in them, which
/// the system's own decoder reads. The files come from strangers, so what is too large, has too many
/// frames or isn't in order doesn't move. Its first frame is shown like any other picture.
/// </summary>
public sealed class MovingPicture
{
    /// <summary>How long one moves when nobody points at it. More would need a button to stop it.</summary>
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    private const int MostFrames = 1000;
    private const long MostPixels = 2_000_000;
    private const byte Trailer = 0x3B;

    /// <summary>Pixels to draw in a second. Large ones are slower instead of keeping the computer busy.</summary>
    private const double Pace = 25_000_000;

    private MovingPicture(int width, int height, ImmutableArray<PictureFrame> frames) => (Width, Height, Frames) = (width, height, frames);

    public int Width { get; }

    public int Height { get; }

    public ImmutableArray<PictureFrame> Frames { get; }

    /// <summary>Whether one moves now.</summary>
    /// <param name="isStill">The system is set to show no animations, which goes before everything.</param>
    /// <param name="isPointedAt">The mouse is over it. Going away stops it.</param>
    /// <param name="moved">How long it has moved since it was shown, or since its message was selected.</param>
    public static bool Moves(Motion choice, bool isStill, bool isPointedAt, bool isSelected, TimeSpan moved) =>
        choice != Motion.Never && !isStill && (isPointedAt || (moved < Longest && (isSelected || choice == Motion.Always)));

    /// <summary>The frames of a file, or null when it has only one or shouldn't move.</summary>
    public static MovingPicture? Read(ReadOnlySpan<byte> file)
    {
        if (!IsGif(file))
        {
            return null;
        }

        var (width, height) = (Number(file[6..]), Number(file[8..]));
        if ((long)width * height is 0 or > MostPixels)
        {
            return null;
        }

        var frames = ImmutableArray.CreateBuilder<PictureFrame>();
        var at = StartOf(file);
        while (Next(file, ref at) is { Length: > 0 } frame)
        {
            if (frame.Width == 0 || frame.Height == 0 || frame.Left + frame.Width > width || frame.Top + frame.Height > height || frames.Count == MostFrames)
            {
                return null;
            }

            frames.Add(frame);
        }

        // The first is what is shown while nothing moves, so it has to be a whole picture.
        return frames.Count > 1 && (frames[0].Width, frames[0].Height) == (width, height) ? new(width, height, frames.ToImmutable()) : null;
    }

    /// <summary>One frame as a file of its own, for the decoder.</summary>
    public byte[] FileOf(ReadOnlySpan<byte> file, int frame) => Cut(file, Frames[frame]);

    /// <summary>
    /// The file with only the first of its pictures, or nothing when it is of a kind that can't be
    /// cut and has far too many. Decoders make something for each, and a small file can have so many
    /// that the program would stand still for minutes.
    /// </summary>
    public static ReadOnlyMemory<byte> FirstOnly(ReadOnlyMemory<byte> file)
    {
        var all = file.Span;
        if (IsGif(all))
        {
            var at = StartOf(all);
            var first = Next(all, ref at);
            return first.Length > 0 ? Cut(all, first) : at >= all.Length ? file : default;
        }

        // Icons say how many they have, WebP has a part for each, and TIFF is for printing.
        var isTooMuch = all.StartsWith((byte[])[0, 0, 1, 0]) ? all.Length > 6 && Number(all[4..]) > 100
            : all.StartsWith("RIFF"u8) ? PartsOf(all) > MostFrames
            : all.StartsWith("II*\0"u8) || all.StartsWith("MM\0*"u8) || all.StartsWith("II+\0"u8) || all.StartsWith("MM\0+"u8);
        return isTooMuch ? default : file;
    }

    private static int PartsOf(ReadOnlySpan<byte> riff)
    {
        var parts = 0;
        for (long at = 12; at + 8 <= riff.Length; parts++)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(riff[((int)at + 4)..]);
            at += 8 + length + (length & 1);
        }

        return parts;
    }

    private static bool IsGif(ReadOnlySpan<byte> file) => file.Length >= 13 && (file.StartsWith("GIF89a"u8) || file.StartsWith("GIF87a"u8));

    private static int StartOf(ReadOnlySpan<byte> file) => 13 + ColorsOf(file[10]);

    private static int Number(ReadOnlySpan<byte> at) => BinaryPrimitives.ReadUInt16LittleEndian(at);

    private static int ColorsOf(byte flags) => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 7) + 1);

    private static byte[] Cut(ReadOnlySpan<byte> file, PictureFrame frame) => [.. file[..StartOf(file)], .. file.Slice(frame.From, frame.Length), Trailer];

    /// <summary>The next whole frame, or one without a length when there is none. Then <paramref name="at"/> is at the end, or where the file isn't in order.</summary>
    private static PictureFrame Next(ReadOnlySpan<byte> file, ref int at)
    {
        var (time, end, from) = (0, FrameEnd.Stays, -1);
        while (at < file.Length)
        {
            if (file[at] == 0x21)
            {
                if (at + 7 < file.Length && file[at + 1] == 0xF9 && file[at + 2] == 4)
                {
                    end = ((file[at + 3] >> 2) & 7) switch { 2 => FrameEnd.Clears, 3 => FrameEnd.GoesBack, _ => FrameEnd.Stays };
                    (time, from) = (Number(file[(at + 4)..]), at);
                }

                at += 2;
                Pass(file, ref at);
            }
            else if (file[at] == 0x2C)
            {
                if (at + 10 >= file.Length)
                {
                    break;
                }

                var place = file[(at + 1)..];
                from = from < 0 ? at : from;
                at += 11 + ColorsOf(place[8]);

                // One that was cut off isn't a frame.
                return Pass(file, ref at)
                    ? new(Number(place), Number(place[2..]), Number(place[4..]), Number(place[6..]), TimeOf(time, (long)Number(file[6..]) * Number(file[8..])), end, from, at - from) : default;
            }
            else
            {
                at = file[at] == Trailer ? file.Length : at;
                return default;
            }
        }

        at = file.Length;
        return default;
    }

    /// <summary>Goes over the blocks that follow, each with its length before it, and tells whether they end.</summary>
    private static bool Pass(ReadOnlySpan<byte> file, ref int at)
    {
        while (at < file.Length)
        {
            var length = file[at];
            at += 1 + length;
            if (length == 0)
            {
                return true;
            }
        }

        at = file.Length;
        return false;
    }

    /// <summary>In hundredths of a second in the file. Hardly any time at all stands for the usual, as in browsers.</summary>
    private static TimeSpan TimeOf(int hundredths, long pixels)
    {
        var wanted = TimeSpan.FromMilliseconds(hundredths <= 1 ? 100 : hundredths * 10);
        var least = TimeSpan.FromSeconds(Math.Max(0.03, pixels / Pace));
        return wanted > least ? wanted : least;
    }
}

/// <summary>
/// Puts the frames of a moving picture on each other, and slows down those that flash. Pixels are
/// four bytes each: blue, green, red and alpha.
/// </summary>
public sealed class MovingCanvas
{
    /// <summary>More than three flashes in a second can cause seizures. Each is a change to light and one back.</summary>
    private static readonly TimeSpan BetweenFlashes = TimeSpan.FromSeconds(1 / 6.0);

    private const int Samples = 5000;

    private static readonly float[] LightOf = [.. Enumerable.Range(0, 256).Select(v => (float)(ReadableColors.Contrast(new((byte)v, (byte)v, (byte)v), Rgb.Black) - 1) * 0.05f)];

    private readonly MovingPicture _picture;
    private readonly byte[] _pixels;
    private readonly float[] _light;
    private readonly int _step;
    private byte[]? _before;
    private int _shown = -1;

    public MovingCanvas(MovingPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        _picture = picture;
        var pixels = picture.Width * picture.Height;
        _pixels = new byte[pixels * 4];

        // Not in columns, or stripes could be missed.
        _step = Math.Max(1, pixels / Samples);
        _step += _step > 1 && picture.Width % _step == 0 ? 1 : 0;
        _light = new float[((pixels - 1) / _step) + 1];
    }

    /// <summary>The whole picture as it is now.</summary>
    public ReadOnlySpan<byte> Pixels => _pixels;

    /// <summary>The number of the frame that comes next.</summary>
    public int Next => (_shown + 1) % _picture.Frames.Length;

    /// <summary>Draws the next frame, and gives how long to show it.</summary>
    /// <param name="frame">Its own pixels, only as large as it is.</param>
    public TimeSpan Draw(ReadOnlySpan<byte> frame)
    {
        var next = Next;
        var place = _picture.Frames[next];
        if (frame.Length != place.Width * place.Height * 4)
        {
            throw new ArgumentException("The frame has another size than the file says", nameof(frame));
        }

        if (next == 0)
        {
            Array.Clear(_pixels);
        }
        else
        {
            End(_picture.Frames[_shown]);
        }

        if (place.End == FrameEnd.GoesBack)
        {
            _before ??= new byte[_pixels.Length];
            _pixels.CopyTo(_before, 0);
        }

        for (var y = 0; y < place.Height; y++)
        {
            var from = frame.Slice(y * place.Width * 4, place.Width * 4);
            var to = _pixels.AsSpan((((place.Top + y) * _picture.Width) + place.Left) * 4, place.Width * 4);
            for (var x = 0; x < from.Length; x += 4)
            {
                if (from[x + 3] != 0)
                {
                    from.Slice(x, 4).CopyTo(to[x..]);
                }
            }
        }

        var isFirst = _shown < 0;
        _shown = next;
        return Flashes() && !isFirst && place.Time < BetweenFlashes ? BetweenFlashes : place.Time;
    }

    private void End(PictureFrame last)
    {
        if (last.End == FrameEnd.GoesBack)
        {
            _before!.CopyTo(_pixels, 0);
        }
        else if (last.End == FrameEnd.Clears)
        {
            for (var y = 0; y < last.Height; y++)
            {
                _pixels.AsSpan((((last.Top + y) * _picture.Width) + last.Left) * 4, last.Width * 4).Clear();
            }
        }
    }

    /// <summary>A quarter or more of the picture became much lighter or darker, as the guidelines for the web measure it.</summary>
    private bool Flashes()
    {
        var changed = 0;
        for (var i = 0; i < _light.Length; i++)
        {
            var at = i * _step * 4;
            var light = (0.0722f * LightOf[_pixels[at]]) + (0.7152f * LightOf[_pixels[at + 1]]) + (0.2126f * LightOf[_pixels[at + 2]]);
            changed += Math.Abs(light - _light[i]) >= 0.1f && Math.Min(light, _light[i]) < 0.8f ? 1 : 0;
            _light[i] = light;
        }

        return changed * 4 >= _light.Length;
    }
}
