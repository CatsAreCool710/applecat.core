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

using System.Globalization;
using MetadataExtractor;
using MetadataExtractor.Formats.Avi;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Iptc;
using MetadataExtractor.Formats.Mkv;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.Xmp;
using MetadataExtractor.Util;

namespace AppleCat.Core;

/// <summary>What a file tells besides what it shows.</summary>
internal enum Telling
{
    Nothing,

    /// <summary>When it was made, by whom, with what, and the like.</summary>
    Something,

    /// <summary>Where it was made.</summary>
    Place,
}

/// <summary>Looks for what pictures and films tell about those who made them, in the kinds that can't be cleaned too.</summary>
internal static class TellingData
{
    /// <summary>What is only needed to show a picture: its size, how it is packed, its colors, and which way is up.</summary>
    private static readonly HashSet<int> Shown =
    [
        0x1, 0x2, 0xFE, 0xFF, 0x100, 0x101, 0x102, 0x103, 0x106, 0x107, 0x108, 0x109, 0x10A, 0x111, 0x112, 0x115, 0x116, 0x117, 0x118, 0x119,
        0x11A, 0x11B, 0x11C, 0x122, 0x123, 0x124, 0x125, 0x128, 0x129, 0x12D, 0x13D, 0x13E, 0x13F, 0x140, 0x141, 0x142, 0x143, 0x144, 0x145,
        0x14A, 0x14C, 0x14D, 0x14E, 0x150, 0x152, 0x153, 0x154, 0x155, 0x156, 0x15B, 0x200, 0x201, 0x202, 0x203, 0x205, 0x206, 0x207, 0x208, 0x209,
        0x211, 0x212, 0x213, 0x214, 0x22F, 0x1000, 0x1001, 0x1002, 0x8769, 0x8773, 0x9000, 0x9101, 0xA000, 0xA001, 0xA002, 0xA003, 0xA005, 0xA500,
        0xEA1C,
    ];

    /// <summary>What a film is meant to say of itself.</summary>
    private static readonly HashSet<int> Titles =
    [
        QuickTimeMetadataHeaderDirectory.TagAlbum, QuickTimeMetadataHeaderDirectory.TagArtist, QuickTimeMetadataHeaderDirectory.TagArtwork,
        QuickTimeMetadataHeaderDirectory.TagCopyright, QuickTimeMetadataHeaderDirectory.TagDirector, QuickTimeMetadataHeaderDirectory.TagTitle,
        QuickTimeMetadataHeaderDirectory.TagGenre, QuickTimeMetadataHeaderDirectory.TagProducer, QuickTimeMetadataHeaderDirectory.TagPublisher,
        QuickTimeMetadataHeaderDirectory.TagRating, QuickTimeMetadataHeaderDirectory.TagDisplayName, QuickTimeMetadataHeaderDirectory.TagSubtitle,
    ];

    /// <summary>The same, and what programs write about the file itself, where it goes by names.</summary>
    private static readonly HashSet<string> TitleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ALBUM", "ARTIST", "TITLE", "GENRE", "COPYRIGHT", "DIRECTOR", "PRODUCER", "PUBLISHER", "RATING", "SUBTITLE", "LANGUAGE",
        "ENCODER", "DURATION", "BPS", "NUMBER_OF_FRAMES", "NUMBER_OF_BYTES", "HANDLER_NAME", "VENDOR_ID", "MAJOR_BRAND", "MINOR_VERSION",
        "COMPATIBLE_BRANDS", "SOURCE_ID", "_STATISTICS_WRITING_APP", "_STATISTICS_TAGS",
    };

    /// <summary>Whether these are pictures and films that can tell such things. Others go as they are, unless they tell a place.</summary>
    public static bool Can(FileType type) => type
        is FileType.Jpeg or FileType.Png or FileType.Gif or FileType.Tiff or FileType.Psd or FileType.WebP or FileType.Heif or FileType.Avif
        or FileType.Arw or FileType.Crw or FileType.Cr2 or FileType.Nef or FileType.Orf or FileType.Raf or FileType.Rw2 or FileType.Crx or FileType.Dng
        or FileType.GoPro or FileType.Kdc or FileType.ThreeFR or FileType.Pef or FileType.Srw
        or FileType.QuickTime or FileType.Mp4 or FileType.Avi or FileType.Mkv or FileType.WebM;

    /// <summary>What there is in a file. Damaged ones can throw anything here.</summary>
    public static Telling In(Stream file)
    {
        file.Position = 0;
        var parts = ImageMetadataReader.ReadMetadata(file);
        if (parts.Any(TellsPlace))
        {
            return Telling.Place;
        }

        // Songs have the same form as films, and their names and dates are meant to be seen.
        var isSong = parts.OfType<QuickTimeFileTypeDirectory>().Any(d => d.GetString(QuickTimeFileTypeDirectory.TagMajorBrand) is { } brand
            && (brand.StartsWith("M4A", StringComparison.Ordinal) || brand.StartsWith("M4B", StringComparison.Ordinal)));
        return !isSong && parts.Any(TellsSomething) ? Telling.Something : Telling.Nothing;
    }

    private static bool TellsPlace(MetadataExtractor.Directory part) => part switch
    {
        XmpDirectory xmp => xmp.GetXmpProperties().Any(p => IsPlace(p.Key) && p.Value.Length > 0),
        MkvSimpleTagDirectory tag => IsPlace(NameOf(tag)),
        _ => part.Tags.Any(t => IsPlace(t.Name) && !string.IsNullOrWhiteSpace(t.Description)) || UnknownKeys(part).Any(IsPlace),
    };

    // "Subject Location" is a place in the picture.
    private static bool IsPlace(string name) =>
        name.Contains("GPS", StringComparison.OrdinalIgnoreCase) || name.Contains("Latitude", StringComparison.OrdinalIgnoreCase)
        || (name.Contains("Location", StringComparison.OrdinalIgnoreCase) && !name.Contains("Subject", StringComparison.OrdinalIgnoreCase));

    private static bool TellsSomething(MetadataExtractor.Directory part) => part switch
    {
        XmpDirectory xmp => xmp.GetXmpProperties().Count > 0,
        IptcDirectory => part.Tags.Any(t => t.Type is not (IptcDirectory.TagEnvelopeRecordVersion or IptcDirectory.TagApplicationRecordVersion or IptcDirectory.TagCodedCharacterSet)),
        GpsDirectory => part.Tags.Any(t => t.Type != GpsDirectory.TagVersionId),
        ExifInteropDirectory => false,
        ExifDirectoryBase => part.Tags.Any(t => !Shown.Contains(t.Type) && !string.IsNullOrWhiteSpace(t.Description)),
        QuickTimeMovieHeaderDirectory => HasDate(part, QuickTimeMovieHeaderDirectory.TagCreated) || HasDate(part, QuickTimeMovieHeaderDirectory.TagModified),
        QuickTimeTrackHeaderDirectory => HasDate(part, QuickTimeTrackHeaderDirectory.TagCreated) || HasDate(part, QuickTimeTrackHeaderDirectory.TagModified),
        QuickTimeMetadataHeaderDirectory => part.Tags.Any(t => !Titles.Contains(t.Type)) || UnknownKeys(part).Any(k => !TitleNames.Contains(k)),
        MkvSegmentDirectory => part.ContainsTag(MkvSegmentDirectory.TagDateUtc),
        MkvSimpleTagDirectory => NameOf(part) is var name && !TitleNames.Contains(name),
        AviDirectory => part.ContainsTag(AviDirectory.TagDateTimeOriginal),
        _ => part.GetType().Namespace?.EndsWith(".Makernotes", StringComparison.Ordinal) == true || part.Name == "GIF Comment",
    };

    private static string NameOf(MetadataExtractor.Directory tag) => tag.GetString(MkvSimpleTagDirectory.TagName) ?? "";

    /// <summary>The names of what the library found in a film without knowing it. It has them only in what it says about them.</summary>
    private static IEnumerable<string> UnknownKeys(MetadataExtractor.Directory part) => part is not QuickTimeMetadataHeaderDirectory ? []
        : part.Errors.Select(e => e.IndexOf('"', StringComparison.Ordinal) is >= 0 and var start && e.LastIndexOf('"') is var end && end > start ? e[(start + 1)..end] : e);

    /// <summary>Films without a date have the first second of 1904 there.</summary>
    private static bool HasDate(MetadataExtractor.Directory part, int tag) =>
        part.GetObject(tag) is { } value && (value is not DateTime date || date.ToUniversalTime().Year > 1904) && Convert.ToString(value, CultureInfo.InvariantCulture)?.Length > 0;
}
