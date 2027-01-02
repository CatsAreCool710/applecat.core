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

using System.Net;
using System.Text;
using ExifLibrary;

namespace AppleCat.Core.Tests;

public sealed class HiddenDataTests
{
    private static readonly byte[] Jpeg = Convert.FromBase64String("/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAAMCAgMCAgMDAwMEAwMEBQgFBQQEBQoHBwYIDAoMDAsKCwsNDhIQDQ4RDgsLEBYQERMUFRUVDA8XGBYUGBIUFRT/2wBDAQMEBAUEBQkFBQkUDQsNFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBT/wAARCAAIAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDlP2X9A/49Pl9KKKK04p4IyT+0p/uv6+4+Z40xNT+1qmp//9k=");
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAACFSURBVChTFcoxEQBBCMDAU4ISlKCEMipQghIM5ee33sd7Ek/yST3pJ/Nkn9zz8UIiJEMqpEMmZEMu/pASKZlSKZ0yKZty+YeSKMmSKumSKdmSqz+0REu2VEu3TMu2XP9hJEZypEZ6ZEZ25OYPK7GSK7XSK7OyK7d/OImTPKmTPpmTPbnzA5WilEGrlfr3AAAAAElFTkSuQmCC");

    /// <summary>A photo as phones make them.</summary>
    private static byte[] Photo()
    {
        var photo = (JPEGFile)ImageFile.FromStream(new MemoryStream(Jpeg));
        photo.Properties.Set(ExifTag.GPSLatitude, 61f, 13f, 5f);
        photo.Properties.Set(ExifTag.GPSLatitudeRef, GPSLatitudeRef.North);
        photo.Properties.Set(ExifTag.Orientation, Orientation.RotatedRight);
        photo.Properties.Set(ExifTag.Make, "Cat phone");
        photo.Properties.Set(ExifTag.DateTimeOriginal, new DateTime(2026, 12, 29, 8, 5, 0));
        var file = new MemoryStream();
        photo.Save(file);
        return file.ToArray();
    }

    private static bool Has(byte[] file, string text) => file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;

    /// <summary>The picture itself, which comes last in a JPEG.</summary>
    private static byte[] Drawn(byte[] jpeg) => jpeg[jpeg.AsSpan().IndexOf<byte>([0xFF, 0xDA])..];

    [Fact]
    public void A_photo_loses_all_but_which_way_is_up()
    {
        var photo = Photo();
        Assert.True(TellingData.In(new MemoryStream(photo)) == Telling.Place && Has(photo, "Cat phone") && Has(photo, "2026:12:29"));
        var file = new MemoryStream(photo);
        var clean = HiddenData.Check(file).Clean;
        Assert.NotNull(clean);
        Assert.Equal(0, file.Position);
        Assert.False(TellingData.In(new MemoryStream(clean)) != Telling.Nothing || Has(clean, "Cat phone") || Has(clean, "2026:12:29"));
        Assert.Equal(Orientation.RotatedRight, ImageFile.FromStream(new MemoryStream(clean)).Properties.Get<ExifEnumProperty<Orientation>>(ExifTag.Orientation).Value);
        Assert.Equal(Drawn(Jpeg), Drawn(clean));

        // Some phones put a short film behind the picture.
        clean = HiddenData.Check(new MemoryStream([.. photo, .. "a film from 61.2, -149.9"u8])).Clean;
        Assert.False(Has(clean!, "a film"));

        // Or a second picture, which has its own.
        Assert.Equal(Jpeg, HiddenData.Check(new MemoryStream([.. Jpeg, .. photo])).Clean);
        Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream(Jpeg)));
    }

    /// <summary>A part of a PNG, with its length and sum.</summary>
    private static byte[] Chunk(string type, ReadOnlySpan<byte> data)
    {
        byte[] all = [0, 0, 0, 0, .. Encoding.ASCII.GetBytes(type), .. data, 0, 0, 0, 0];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(all, data.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(all.AsSpan(^4..), ~all[4..^4].Aggregate(~0u, (c, b) => Enumerable.Range(0, 8).Aggregate(c ^ b, (d, _) => (d >> 1) ^ ((d & 1) * 0xEDB88320u))));
        return all;
    }

    /// <summary>With parts after its head.</summary>
    private static byte[] PngWith(params byte[][] parts) => [.. Png[..33], .. parts.SelectMany(p => p), .. Png[33..]];

    [Fact]
    public void What_stands_after_a_png_goes()
    {
        foreach (var after in new byte[][] { [10], [13, 10], new byte[500], [.. "more"u8], Png, PngWith(Chunk("tEXt", "Comment\0Ann's kitchen"u8)), Chunk("tEXt", "a\0b"u8), Chunk("IEND", []) })
        {
            Assert.Equal(Png, HiddenData.Check(new MemoryStream([.. Png, .. after])).Clean);
        }

        // Another picture inside, with an end of its own, isn't the end of this one.
        var inside = PngWith(Chunk("tEXt", [.. "a\0"u8, .. Png]));
        Assert.Equal(Png, HiddenData.Check(new MemoryStream(inside)).Clean);
        Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream(Png)));
        Assert.Contains("-keep", HiddenData.Check(new MemoryStream(Png[..^12])).Trouble, StringComparison.Ordinal);
        Assert.Contains("-keep", HiddenData.Check(new MemoryStream([.. Png[..33], 0xFF, 0xFF, 0xFF, 0xFF, .. Png[37..]])).Trouble, StringComparison.Ordinal);
    }

    [Fact]
    public void A_png_keeps_only_what_it_is_drawn_from()
    {
        byte[] zipped;
        using (var packed = new MemoryStream())
        {
            using (var zip = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress))
            {
                zip.Write("Ann"u8);
            }

            zipped = packed.ToArray();
        }

        (string Name, byte[] Data)[] hidden =
        [
            ("caBX", [.. "made by Ann"u8]), ("prVt", [.. "made by Ann"u8]), ("dSIG", [.. "made by Ann"u8]), ("sTER", [1]),
            ("tIME", [7, 234, 12, 29, 8, 5, 0]), ("iTXt", [.. "Author\0\0\0\0\0Ann"u8]), ("zTXt", [.. "Author\0\0"u8, .. zipped]),
        ];
        foreach (var (name, data) in hidden)
        {
            var (clean, trouble) = HiddenData.Check(new MemoryStream(PngWith(Chunk(name, data))));
            Assert.True(clean is not null && Png.AsSpan().SequenceEqual(clean), $"{name}: {trouble}");
        }

        // One that isn't as it should be is told.
        Assert.Contains("-keep", HiddenData.Check(new MemoryStream(PngWith(Chunk("tIME", "made by Ann"u8)))).Trouble, StringComparison.Ordinal);

        // Colors for bright screens, and one that moves, with a part that nobody knows.
        byte[] screen = [.. Chunk("cICP", [9, 16, 0, 1]), .. Chunk("mDCV", new byte[24]), .. Chunk("cLLI", new byte[8])];
        Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream(PngWith(screen))));
        byte[] moving = [.. Chunk("acTL", [0, 0, 0, 1, 0, 0, 0, 0]), .. Chunk("fcTL", [0, 0, 0, 0, 0, 0, 0, 8, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 10, 0, 0])];
        byte[] next = Chunk("fdAT", [0, 0, 0, 1, 1, 2, 3]);
        Assert.Equal((byte[])[.. PngWith(moving)[..^12], .. next, .. Png[^12..]], HiddenData.Check(new MemoryStream([.. PngWith(moving, Chunk("caBX", "Ann"u8))[..^12], .. next, .. Png[^12..]])).Clean);
    }

    /// <summary>What a camera writes, with one short number and one text in it.</summary>
    private static byte[] Exif(byte turn, bool isBig, bool hasMore)
    {
        byte Swap(byte[] pair, int at) => pair[isBig ? 1 - at : at];
        byte[] Short(byte value) => [Swap([value, 0], 0), Swap([value, 0], 1)];
        byte[] Int(byte value) => isBig ? [0, 0, 0, value] : [value, 0, 0, 0];
        byte[] start = [.. isBig ? "MM\0*"u8 : "II*\0"u8, .. Int(8), .. Short((byte)(hasMore ? 2 : 1))];
        byte[] make = hasMore ? [.. isBig ? (byte[])[1, 15] : [15, 1], .. Short(2), .. Int(10), .. Int(38)] : [];
        return [.. start, .. make, .. isBig ? (byte[])[1, 18] : [18, 1], .. Short(3), .. Int(1), .. Short(turn), 0, 0, .. Int(0), .. hasMore ? "Cat phone\0"u8 : []];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_png_stays_turned_as_it_was(bool isBig)
    {
        for (byte turn = 2; turn <= 8; turn++)
        {
            var only = PngWith(Chunk("eXIf", Exif(turn, isBig, hasMore: false)));
            Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream(only)));
            Assert.Equal(only, HiddenData.Check(new MemoryStream(PngWith(Chunk("eXIf", Exif(turn, isBig, hasMore: true))))).Clean);
            Assert.Equal(only, HiddenData.Check(new MemoryStream(PngWith(Chunk("eXIf", Exif(turn, isBig, hasMore: false)), Chunk("tEXt", "Comment\0Ann"u8)))).Clean);
        }

        // Upright, or nonsense, says nothing about the picture.
        Assert.Equal(Png, HiddenData.Check(new MemoryStream(PngWith(Chunk("eXIf", Exif(1, isBig, hasMore: true))))).Clean);
        Assert.Equal(Png, HiddenData.Check(new MemoryStream(PngWith(Chunk("eXIf", Exif(9, isBig, hasMore: true))))).Clean);
        Assert.Equal(Png, HiddenData.Check(new MemoryStream(PngWith(Chunk("eXIf", "nonsense"u8)))).Clean);
    }

    [Fact]
    public void Text_in_a_png_goes_too()
    {
        var png = PngWith(Chunk("tEXt", "Comment\0Ann's kitchen"u8));
        var clean = HiddenData.Check(new MemoryStream(png)).Clean;
        Assert.NotNull(clean);
        Assert.False(Has(clean, "kitchen"));
        Assert.True(Has(clean, "IDAT") && Has(clean, "IEND"));
    }

    [Fact]
    public void Several_pictures_at_once_do_not_count_as_damaged()
    {
        using var together = new Barrier(6);
        var checks = new CheckedFile?[6];
        var threads = Enumerable.Range(0, checks.Length).Select(n => new Thread(() =>
        {
            together.SignalAndWait();
            checks[n] = HiddenData.Check(new MemoryStream(n % 2 == 0 ? Png : Jpeg));
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Assert.All(checks, c => Assert.Null(c!.Trouble));
    }

    [Fact]
    public void Other_files_go_as_they_are_and_damaged_pictures_not_at_all()
    {
        Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream("just a text"u8.ToArray())));
        Assert.Equal(new CheckedFile(null, null), HiddenData.Check(new MemoryStream()));
        Assert.Contains("-keep", HiddenData.Check(new MemoryStream(Photo()[..200])).Trouble, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("-keep ", true)]
    [InlineData("off", true)]
    public void Uploading_cleans_a_photo_unless_told_not_to(string how, bool isKept) => OneThread.Run(async () =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"cat photo {Guid.NewGuid():N}.jpg");
        await File.WriteAllBytesAsync(path, Photo());
        try
        {
            using var server = new ScriptedServer();
            var site = new Site();
            await using var t = new TestApp(server.Config("#a"), web: site) { Server = server };
            _ = t.Network.ConnectAsync();
            await server.Accept();
            await server.Send(":me!u@h JOIN #a");
            await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
            t.App.Preferences.UploadSite = "https://paste.example/";
            if (how == "off")
            {
                Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), "/set upload_clean_pictures off"));
            }

            t.Listener.Take();
            Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), $"/upload {(how == "off" ? "" : how)}{path}"));
            Assert.Equal("PRIVMSG #a https://paste.example/x1.jpg", await server.Expect("PRIVMSG"));
            Assert.Equal(isKept, Has(site.Got, "Cat phone"));
            Assert.Equal(!isKept, t.Listener.Said.Exists(s => s.Contains("without its hidden data", StringComparison.Ordinal)));

            // One that was pasted goes the same way.
            Assert.True(await t.App.Uploads.SendPictureAsync(t.Conversation("#a"), Photo(), "picture.jpg"));
            Assert.Equal("PRIVMSG #a https://paste.example/x1.jpg", await server.Expect("PRIVMSG"));
            Assert.Equal(how == "off", Has(site.Got, "Cat phone"));

            // The user's own file stays as it was.
            Assert.Equal(Photo(), await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [Theory]
    [InlineData("IMG_20260102_030405.jpg", "picture.jpg")]
    [InlineData("PXL_20260102_030405123.MP.jpg", "picture.jpg")]
    [InlineData("20260102030405.JPG", "picture.JPG")]
    [InlineData("IMG-20260102-WA0001.jpeg", "picture.jpeg")]
    [InlineData("Screenshot 2026-01-02 at 3.04.05 PM.png", "picture.png")]
    [InlineData("Screenshot_2026_01_02.png", "picture.png")]
    [InlineData("Foto 02.01.2026.jpg", "picture.jpg")]
    [InlineData("cat 12-29-2026.gif", "picture.gif")]
    [InlineData("cat.2026-01-02", "picture")]
    [InlineData("cats.jpg", "cats.jpg")]
    [InlineData("DSC01234.jpg", "DSC01234.jpg")]
    [InlineData("cat 1920x1080.png", "cat 1920x1080.png")]
    [InlineData("20261301.jpg", "20261301.jpg")]
    [InlineData("99999999999.jpg", "99999999999.jpg")]
    [InlineData("cats 2026.jpg", "cats 2026.jpg")]
    [InlineData("", "")]
    public void A_name_with_a_date_is_left_out(string name, string expected) => Assert.Equal(expected, PictureNames.WithoutDate(name));

    [Fact]
    public void A_cleaned_picture_goes_without_the_date_in_its_name() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var site = new Site();
        await using var t = new TestApp(server.Config(), web: site) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        t.App.Preferences.UploadSite = "https://paste.example/";
        var folder = System.IO.Directory.CreateTempSubdirectory("applecat-names-").FullName;
        try
        {
            var path = Path.Combine(folder, "IMG_20260102_030405.jpg");
            await File.WriteAllBytesAsync(path, Photo());
            Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), $"/upload {path}"));
            Assert.True(Has(site.Got, "picture.jpg") && !Has(site.Got, "20260102"));
            Assert.Contains(t.Listener.Said, s => s.Contains("Sending IMG_20260102_030405.jpg as picture.jpg without its hidden data, ", StringComparison.Ordinal));
            Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#a"), $"/upload -keep {path}"));
            Assert.True(Has(site.Got, "IMG_20260102_030405.jpg"));
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    });

    private sealed class Site : HttpMessageHandler
    {
        public byte[] Got { get; private set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Got = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://paste.example/x1.jpg") };
        }
    }
}
