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

namespace AppleCat.Core.Tests;

/// <summary>What is told about pictures and films before others get them. The files are made here, as small as they can be.</summary>
public sealed class TellingDataTests
{
    private static readonly byte[] SmallWebP = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");
    private static readonly byte[] SmallGif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
    private static readonly byte[] Repeats = [0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0];

    private const string Xmp = """<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:CreateDate="2026-12-29"/></rdf:RDF></x:xmpmeta>""";

    private static byte[] Little(uint value, int size = 4) => [.. Enumerable.Range(0, size).Select(i => (byte)(value >> (8 * i)))];

    private static byte[] Big(uint value, int size = 4) => [.. Little(value, size).Reverse()];

    /// <summary>A picture of one dot, as a TIFF, which is also the form of what cameras write.</summary>
    private static byte[] Tiff(string date)
    {
        byte[] text = [.. Encoding.ASCII.GetBytes(date), 0];
        (int Tag, int Kind, uint Count, uint Value)[] tags =
            [(0x100, 3, 1, 1), (0x101, 3, 1, 1), (0x102, 3, 1, 8), (0x103, 3, 1, 1), (0x106, 3, 1, 1), (0x111, 4, 1, 8), (0x112, 3, 1, 6), (0x116, 3, 1, 1), (0x117, 4, 1, 1)];
        var count = tags.Length + (date.Length > 0 ? 1 : 0);
        var end = (uint)(10 + 2 + (12 * count) + 4);
        return
        [
            .. "II*\0"u8, .. Little(10), 0, 0, .. Little((uint)count, 2),
            .. tags.SelectMany(t => (byte[])[.. Little((uint)t.Tag, 2), .. Little((uint)t.Kind, 2), .. Little(t.Count), .. Little(t.Value)]),
            .. date.Length > 0 ? (byte[])[.. Little(0x132, 2), .. Little(2, 2), .. Little((uint)text.Length), .. Little(end)] : [],
            .. Little(0), .. date.Length > 0 ? text : [],
        ];
    }

    private static byte[] WebP(params (string Name, byte[] Data)[] more)
    {
        byte[] parts = [.. SmallWebP[12..], .. more.SelectMany(m => (byte[])[.. Encoding.ASCII.GetBytes(m.Name), .. Little((uint)m.Data.Length), .. m.Data, .. new byte[m.Data.Length & 1]])];
        parts = more.Length == 0 ? parts : [.. "VP8X"u8, .. Little(10), 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, .. parts];
        return [.. "RIFF"u8, .. Little((uint)(parts.Length + 4)), .. "WEBP"u8, .. parts];
    }

    private static byte[] Box(string name, params byte[][] inside)
    {
        byte[] all = [.. inside.SelectMany(i => i)];
        return [.. Big((uint)all.Length + 8), .. Encoding.Latin1.GetBytes(name), .. all];
    }

    /// <summary>What phones make: the picture, and beside it what the camera wrote.</summary>
    private static byte[] Heic(string kind, byte[]? exif)
    {
        var start = Box("ftyp", Encoding.ASCII.GetBytes(kind), Big(0), Encoding.ASCII.GetBytes("mif1" + kind));
        byte[] data = exif is null ? [] : [.. Big(6), .. "Exif\0\0"u8, .. exif];
        var whole = Meta(0);
        whole = Meta((uint)(start.Length + whole.Length + 8));
        return [.. start, .. whole, .. Box("mdat", data)];

        byte[] Meta(uint at)
        {
            byte[] Item(byte id, string type) => Box("infe", [2, 0, 0, 0, 0, id, 0, 0, .. Encoding.ASCII.GetBytes(type), 0]);
            byte[] Place(byte id, uint length) => [0, id, 0, 0, 0, 1, .. Big(at), .. Big(length)];
            var count = (byte)(exif is null ? 1 : 2);
            return Box("meta", Big(0),
                Box("hdlr", Big(0), Big(0), "pict"u8.ToArray(), new byte[13]),
                Box("pitm", Big(0), [0, 1]),
                Box("iinf", Big(0), [0, count], Item(1, "hvc1"), exif is null ? [] : Item(2, "Exif")),
                exif is null ? [] : Box("iref", Big(0), Box("cdsc", [0, 2, 0, 1, 0, 1])),
                Box("iprp", Box("ipco", Box("ispe", Big(0), Big(1), Big(1))), Box("ipma", Big(0), Big(1), [0, 1, 1, 1])),
                Box("iloc", Big(0), [0x44, 0, 0, count], Place(1, 0), exif is null ? [] : Place(2, (uint)data.Length)));
        }
    }

    /// <summary>A film with nothing in it, that says when it was made, in seconds since 1904.</summary>
    private static byte[] Film(uint made, string kind = "isom") =>
        [.. Box("ftyp", Encoding.ASCII.GetBytes(kind), Big(512), Encoding.ASCII.GetBytes(kind)), .. Box("moov", Box("mvhd", Big(0), Big(made), Big(made), Big(1000), Big(1000), new byte[80]))];

    private static byte[] WebM(bool isDated)
    {
        static byte[] Part(byte[] name, byte[] inside) => [.. name, (byte)(0x40 | (inside.Length >> 8)), (byte)inside.Length, .. inside];
        byte[] about = [.. Part([0x2A, 0xD7, 0xB1], [15, 66, 64]), .. isDated ? Part([0x44, 0x61], [10, 0, 0, 0, 0, 0, 0, 0]) : []];
        return [.. Part([0x1A, 0x45, 0xDF, 0xA3], Part([0x42, 0x82], "webm"u8.ToArray())), .. Part([0x18, 0x53, 0x80, 0x67], Part([0x15, 0x49, 0xA9, 0x66], about))];
    }

    private static byte[] Gif(params byte[][] parts) => [.. SmallGif[..19], .. parts.SelectMany(p => p), .. SmallGif[19..]];

    private static CheckedFile Check(byte[] file, string name = "") => HiddenData.Check(new MemoryStream(file), name);

    [Fact]
    public void What_cannot_be_cleaned_is_told_and_what_has_nothing_goes()
    {
        const string Date = "2026:12:29 08:05:00";
        const uint Dated = 3_880_000_000;
        (string Name, byte[] Plain, byte[] Telling)[] kinds =
        [
            ("webp", WebP(), WebP(("EXIF", Tiff(Date)))),
            ("webp with XMP", WebP(("ICCP", new byte[200])), WebP(("XMP ", Encoding.UTF8.GetBytes(Xmp)))),
            ("heic", Heic("heic", null), Heic("heic", Tiff(Date))),
            ("avif", Heic("avif", Tiff("")), Heic("avif", Tiff(Date))),
            ("tiff", Tiff(""), Tiff(Date)),
            ("mp4", Film(0), Film(Dated)),
            ("mov", Film(0, "qt  "), Film(Dated, "qt  ")),
            ("webm", WebM(false), WebM(true)),
        ];
        foreach (var (name, plain, telling) in kinds)
        {
            Assert.True(Check(plain) == new CheckedFile(null, null), $"{name}: {Check(plain).Trouble}");
            Assert.True(Check(telling) is { Clean: null, Trouble: { } trouble } && trouble.Contains("such as when", StringComparison.Ordinal) && trouble.Contains("/upload -keep", StringComparison.Ordinal), $"{name}: {Check(telling)}");
        }

        // Songs say such things on purpose.
        Assert.Null(Check(Film(Dated, "M4A ")).Trouble);

        // A picture of a kind that nobody here can read. Words, drawings and others aren't photos.
        Assert.Contains("can't look", Check([.. "something new"u8], "cat.jxl").Trouble, StringComparison.Ordinal);
        Assert.All(["cat.png", "notes.txt", "drawing.svg", "main.ts", "", "a.zip"], n => Assert.Equal(new CheckedFile(null, null), Check([.. "something else"u8], n)));
    }

    [Fact]
    public void A_gif_loses_its_words_and_still_moves()
    {
        byte[] words = [0x21, 0xFE, 5, .. "Ann's"u8, 3, 0xE9, 0xFF, 0x80, 0];
        byte[] shown = [0x21, 0x01, 12, .. new byte[12], 3, .. "Ann"u8, 0];
        byte[] xmp = [0x21, 0xFF, 11, .. "XMP DataXMP"u8, .. Encoding.UTF8.GetBytes(Xmp), 1, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i)), 0];
        byte[] made = [0x21, 0xFF, 11, .. "MadeByAnn01"u8, 2, 1, 2, 0];
        var clean = Gif(Repeats);
        Assert.Equal(new CheckedFile(null, null), Check(clean));
        Assert.Equal(new CheckedFile(null, null), Check(SmallGif));
        foreach (var hidden in new[] { words, shown, xmp, made })
        {
            Assert.Equal(clean, Check(Gif(Repeats, hidden)).Clean);
        }

        Assert.Equal(clean, Check([.. clean, .. "and more"u8]).Clean);
        Assert.Contains("-keep", Check([.. clean[..15]]).Trouble, StringComparison.Ordinal);
    }

    [Fact]
    public void Damaged_files_always_get_an_answer()
    {
        const string Date = "2026:12:29 08:05:00";
        byte[][] files = [WebP(("EXIF", Tiff(Date)), ("XMP ", Encoding.UTF8.GetBytes(Xmp))), Heic("heic", Tiff(Date)), Tiff(Date), Film(1), WebM(true), Gif(Repeats, [0x21, 0xFE, 1, 65, 0])];
        var random = new Random(5);
        foreach (var file in files)
        {
            for (var i = 0; i < 300; i++)
            {
                byte[] damaged = [.. file];
                for (var j = random.Next(1, 6); j > 0; j--)
                {
                    damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
                }

                Assert.NotNull(Check(damaged[..random.Next(1, damaged.Length + 1)]));
            }
        }
    }

    [Fact]
    public void A_file_that_was_held_back_can_be_sent_after_all() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var site = new Site();
        await using var t = new TestApp(server.Config(), web: site) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Send(":me!u@h JOIN #a");
        await t.Until(() => t.Network.Find("#a")?.IsIn == true, "in #a");
        t.App.Preferences.UploadSite = "https://paste.example/";
        var photo = Heic("heic", Tiff("2026:12:29 08:05:00"));
        var path = Path.Combine(Path.GetTempPath(), $"applecat {Guid.NewGuid():N}.heic");
        var where = t.Conversation("#a");
        try
        {
            Assert.False(await Commands.TypedAsync(t.App, where, "/upload -keep"));
            Assert.Null(t.App.Uploads.HeldBack);
            await File.WriteAllBytesAsync(path, photo);
            Assert.False(await Commands.TypedAsync(t.App, where, $"/upload {path}"));
            Assert.Contains(t.Listener.Said, s => s.Contains("wasn't sent: it has hidden data", StringComparison.Ordinal));
            Assert.Empty(site.Got);
            Assert.Equal((where, Path.GetFileName(path)), (t.App.Uploads.HeldBack!.Where, t.App.Uploads.HeldBack.Name));
            Assert.Equal("it has hidden data that can't be removed from this kind of file, such as when it was taken", t.App.Uploads.HeldBack.Why);
            Assert.True(await Commands.TypedAsync(t.App, where, "/upload -keep"));
            Assert.Null(t.App.Uploads.HeldBack);
            Assert.DoesNotContain(t.Listener.Said, s => s.Contains(Uploads.NotEncrypted, StringComparison.Ordinal));
            Assert.True(site.Got.AsSpan().IndexOf(photo) >= 0);

            // Only once, and also one that was pasted.
            site.Got = [];
            Assert.False(await Commands.TypedAsync(t.App, where, "/upload -keep"));
            Assert.False(await t.App.Uploads.SendPictureAsync(where, photo, "picture.heic"));
            Assert.Empty(site.Got);
            Assert.True(await t.App.Uploads.SendHeldBackAsync(where));
            Assert.True(site.Got.AsSpan().IndexOf(photo) >= 0);

            // In an encrypted chat it is said that the file isn't, before it goes. A window has asked about that before.
            Assert.Null(t.App.Uploads.HeldBack);
            Assert.True(await Commands.TypedAsync(t.App, where, "/setkey cbc:correct-horse"));
            Assert.True(Uploads.IsEncryptedChat(where));
            foreach (var typed in new[] { path, "-keep", $"-keep {path}" })
            {
                t.Listener.Take();
                Assert.Equal(typed != path, await Commands.TypedAsync(t.App, where, "/upload " + typed));
                Assert.Equal(typed != path, t.Listener.Said.Exists(s => s.Contains("Sending ", StringComparison.Ordinal) && s.EndsWith(". The file itself isn't encrypted, and the site can see it", StringComparison.Ordinal)));
            }

            t.Listener.Take();
            Assert.True(await t.App.Uploads.SendFileAsync(where, path, keepsHidden: true));
            Assert.DoesNotContain(t.Listener.Said, s => s.Contains(Uploads.NotEncrypted, StringComparison.Ordinal));

            // One that can't be read is closed too, so that the user can delete it.
            await File.WriteAllBytesAsync(path, photo[..^40]);
            Assert.False(await Commands.TypedAsync(t.App, where, $"/upload {path}"));
            await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

            File.Delete(path);
            Assert.False(await Commands.TypedAsync(t.App, where, "/upload -keep"));
        }
        finally
        {
            File.Delete(path);
        }
    });

    private sealed class Site : HttpMessageHandler
    {
        public byte[] Got { get; set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Got = await request.Content!.ReadAsByteArrayAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("https://paste.example/x1.heic") };
        }
    }
}
