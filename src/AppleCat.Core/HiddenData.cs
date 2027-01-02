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
using System.Text;
using ExifLibrary;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Util;
using MimeMapping;

namespace AppleCat.Core;

/// <summary>What to do with a file before others get it.</summary>
/// <param name="Clean">The picture without its hidden data, or null when the file goes as it is.</param>
/// <param name="Trouble">Why the file shouldn't go, or null.</param>
internal sealed record CheckedFile(byte[]? Clean, string? Trouble);

/// <summary>
/// Phones and cameras write into a picture where and when it was taken, and with what. This takes
/// it out and leaves the picture itself as it is, to the byte.
/// </summary>
internal static class HiddenData
{
    /// <summary>Pictures are far smaller, and are held in memory for this.</summary>
    private const long Longest = 200_000_000;

    private static readonly HashSet<string> Readable =
        ["image/png", "image/jpeg", "image/gif", "image/webp", "image/tiff", "image/bmp", "image/x-icon", "image/vnd.microsoft.icon", "image/svg+xml"];

    internal const string AsItIs = "/upload -keep sends it as it is";

    /// <summary>
    /// Looks through a file, and cleans it when it is a picture that has something hidden. When that can't be
    /// taken out, or it can't be told, the answer says so, and the user decides. Leaves the stream at its start.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="name">What it is called, to know a picture of a kind that can't be read here.</param>
    public static CheckedFile Check(Stream file, string name = "")
    {
        ArgumentNullException.ThrowIfNull(file);
        var type = FileType.Unknown;
        try
        {
            file.Position = 0;
            type = FileTypeDetector.DetectFileType(file);
            file.Position = 0;
            if (type is FileType.Jpeg or FileType.Png or FileType.Gif)
            {
                return Clean(file, type);
            }

            if (type == FileType.Unknown)
            {
                // A drawing in words is no photo, and neither is what only has the name of a kind that is known here.
                var kind = MimeUtility.GetMimeMapping(name);
                return kind.StartsWith("image/", StringComparison.Ordinal) && !Readable.Contains(kind)
                    ? new CheckedFile(null, $"AppleCat can't look for hidden data in this kind of picture. {AsItIs}") : new CheckedFile(null, null);
            }

            return TellingData.In(file) switch
            {
                Telling.Place => new CheckedFile(null, $"it says where it was taken, and that can't be removed from this kind of file. {AsItIs}"),
                Telling.Something when TellingData.Can(type) => new CheckedFile(null, $"it has hidden data that can't be removed from this kind of file, such as when it was taken. {AsItIs}"),
                _ => new CheckedFile(null, null),
            };
        }
#pragma warning disable CA1031 // Whatever is wrong with the file, it must not go out unseen, or end without a word.
        catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            return new CheckedFile(null, TellingData.Can(type) ? $"it can't be told what is hidden in it, as it seems to be damaged. {AsItIs}" : null);
        }
        finally
        {
            file.Position = 0;
        }
    }

    /// <summary>
    /// The library makes a table as it is first used. A second picture at that moment would be checked with half of it,
    /// and count as damaged.
    /// </summary>
    private static readonly Lock OneAtATime = new();

    private static CheckedFile Clean(Stream file, FileType type)
    {
        if (file.Length > Longest)
        {
            return new CheckedFile(null, $"it is too big to look for hidden data. {AsItIs}");
        }

        lock (OneAtATime)
        {
            return CleanOne(file, type);
        }
    }

    private static CheckedFile CleanOne(Stream file, FileType type)
    {
        try
        {
            using var before = new MemoryStream((int)file.Length);
            file.CopyTo(before);
            before.Position = 0;

            // The library takes what stands after the end of a PNG for more of it, and fails.
            var end = type == FileType.Png ? EndOf(before.GetBuffer().AsSpan(0, (int)before.Length)) : before.Length;
            using var whole = new MemoryStream(before.GetBuffer(), 0, (int)end, writable: false);
            var picture = ImageFile.FromStream(whole);
            var hadAny = picture switch
            {
                JPEGFile jpeg when jpeg.Sections.Exists(s => s.Marker == JPEGMarker.SOS) => Strip(jpeg),
                PNGFile png when png.Chunks.Exists(c => c.Type == "IEND") => Strip(png, TurnOf(before)),
                GIFFile gif when gif.Blocks.Exists(b => b is GIFImageDescriptor) => Strip(gif),
                _ => throw new InvalidDataException("It ends before the picture"),
            };

            using var after = new MemoryStream((int)before.Length);
            picture.Save(after);

            // Files can have something after the picture, such as a short film with the place in it, or another picture.
            if (!hadAny ? after.Length >= before.Length : after.GetBuffer().AsSpan(0, (int)after.Length).SequenceEqual(before.GetBuffer().AsSpan(0, (int)before.Length)))
            {
                return new CheckedFile(null, null);
            }

            after.Position = 0;
            return TellingData.In(after) != Telling.Nothing ? throw new InvalidDataException() : new CheckedFile(after.ToArray(), null);
        }
#pragma warning disable CA1031 // Whatever is wrong with the file, it must not go out unseen.
        catch (Exception e) when (e is not OutOfMemoryException)
#pragma warning restore CA1031
        {
            return new CheckedFile(null, $"its hidden data can't be removed, as the picture seems to be damaged. {AsItIs}");
        }
    }

    /// <summary>Takes out all but what is needed to show the picture right. Returns whether there was something.</summary>
    private static bool Strip(JPEGFile picture)
    {
        // Without this one, a photo could lie on its side.
        var hidden = picture.Properties.Where(p => ExifTagFactory.GetTagIFD(p.Tag) != IFD.JFIF && p.Tag != ExifTag.Orientation).ToList();
        hidden.ForEach(p => picture.Properties.Remove(p));
        var hadSmall = picture.Thumbnail is { Length: > 0 };
        picture.Thumbnail = null!;
        return picture.Sections.RemoveAll(s => !IsNeeded(s)) > 0 || hidden.Count > 0 || hadSmall;
    }

    private static bool IsNeeded(JPEGSection section)
    {
        bool Begins(string name) => section.Header.AsSpan().StartsWith(Encoding.ASCII.GetBytes(name));
        return section.Marker switch
        {
            JPEGMarker.APP0 => Begins("JFIF\0"),
            JPEGMarker.APP1 => Begins("Exif\0"),
            JPEGMarker.APP2 => Begins("ICC_PROFILE\0"),
            JPEGMarker.APP14 => Begins("Adobe"),
            > JPEGMarker.APP0 and <= JPEGMarker.APP15 or JPEGMarker.COM => false,
            _ => true,
        };
    }

    /// <summary>What a PNG is drawn from: its size and colors, the picture, how large it is meant to be, and how it moves.</summary>
    private static readonly string[] Drawn =
        ["IHDR", "PLTE", "IDAT", "IEND", "tRNS", "gAMA", "cHRM", "sRGB", "iCCP", "cICP", "mDCV", "cLLI", "sBIT", "bKGD", "pHYs", "acTL", "fcTL", "fdAT"];

    /// <param name="picture">The picture.</param>
    /// <param name="turn">Which way is up in it, or 1 when it is as it should be. Without this, it could lie on its side.</param>
    private static bool Strip(PNGFile picture, int turn)
    {
        var had = picture.Properties.Count > 0;
        picture.Properties.Clear();
        if (turn is > 1 and <= 8 && picture.Chunks.Find(c => c.Type == "eXIf") is { } exif)
        {
            // In the order of bytes that it was in, so that one with nothing else in it stays as it is.
            byte[] little = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, (byte)turn, 0, 0, 0, 0, 0, 0, 0];
            byte[] big = [(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)turn, 0, 0, 0, 0, 0, 0];
            var only = exif.Data is [(byte)'M', ..] ? big : little;
            had |= !exif.Data.AsSpan().SequenceEqual(only);
            exif.Data = only;
            exif.UpdateCRC();
            return picture.Chunks.RemoveAll(c => c != exif && !Drawn.Contains(c.Type)) > 0 || had;
        }

        return picture.Chunks.RemoveAll(c => !Drawn.Contains(c.Type)) > 0 || had;
    }

    /// <summary>What a GIF has for programs, that says how often it moves or what its colors are.</summary>
    private static readonly string[] Moving = ["NETSCAPE2.0", "ANIMEXTS1.0", "ICCRGBG1012"];

    private static bool Strip(GIFFile picture)
    {
        picture.Properties.Clear();
        return picture.Blocks.RemoveAll(b => b switch
        {
            GIFCommentExtension or GIFPlainTextExtension => true,
            GIFApplicationExtension own => !Moving.Contains(Encoding.ASCII.GetString([.. own.ApplicationIdentifier, .. own.AuthenticationCode])),
            _ => false,
        }) > 0;
    }

    private static int TurnOf(Stream png)
    {
        png.Position = 0;
        return ImageMetadataReader.ReadMetadata(png).OfType<ExifIfd0Directory>().Select(d => d.TryGetInt32(ExifDirectoryBase.TagOrientation, out var turn) ? turn : 1).FirstOrDefault(1);
    }

    /// <summary>How many bytes of a PNG are the picture. Each part of it says how long it is, and the last has a name of its own.</summary>
    private static int EndOf(ReadOnlySpan<byte> png)
    {
        const int Around = 12;
        for (long at = 8; at + Around <= png.Length; at += Around + BinaryPrimitives.ReadUInt32BigEndian(png[(int)at..]))
        {
            if (png.Slice((int)at + 4, 4).SequenceEqual("IEND"u8))
            {
                return (int)Math.Min(png.Length, at + Around + BinaryPrimitives.ReadUInt32BigEndian(png[(int)at..]));
            }
        }

        return png.Length;
    }
}
