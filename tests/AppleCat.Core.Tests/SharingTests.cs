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
using System.Net.Sockets;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>What goes to other people and other devices: files, and what is muted and pinned.</summary>
public sealed class SharingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-test-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Sends_a_file_and_hands_out_the_link() => OneThread.Run(async () =>
    {
        using var web = new HttpListener();
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            web.Prefixes.Add($"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/");
        }

        web.Start();
        var place = web.Prefixes.Single();
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#cats")) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept();
        await server.Expect("JOIN");
        await server.Send(":me!u@h JOIN #cats");
        await t.Until(() => t.Network.Find("#cats")?.IsIn == true, "in the channel");
        var here = t.Conversation("#cats");
        var file = Path.Combine(_folder, "my cat.png");
        await File.WriteAllTextAsync(file, "meow");

        Assert.False(await Commands.TypedAsync(t.App, here, "/upload " + file));
        Assert.Equal("This server doesn't support file uploads", t.App.Announcer.Last);
        await server.Send($":s 005 me soju.im/FILEHOST={place} :ok");
        await t.Until(() => t.Network.CanUpload, "taking files");
        Assert.False(await Commands.TypedAsync(t.App, here, "/upload " + file + "x"));

        async Task<(string? Type, string Body)> Serve()
        {
            while (true)
            {
                var asked = await web.GetContextAsync();
                if (asked.Request.HttpMethod == "OPTIONS")
                {
                    asked.Response.StatusCode = 204;
                    asked.Response.Close();
                    continue;
                }

                using var reader = new StreamReader(asked.Request.InputStream);
                var body = await reader.ReadToEndAsync();
                asked.Response.StatusCode = 201;
                asked.Response.AddHeader("Location", "/files/1.png");
                asked.Response.Close();
                return (asked.Request.ContentType, body);
            }
        }

        // With nobody to take the link, it is said in the channel.
        var served = Serve();
        Assert.True(await Commands.TypedAsync(t.App, here, $"/upload \"{file}\""));
        Assert.Equal(("image/png", "meow"), await served);
        Assert.Equal($"PRIVMSG #cats {place}files/1.png", (await server.Expect("PRIVMSG")).Replace(" :", " ", StringComparison.Ordinal));

        var links = new List<string>();
        t.App.Uploads.Finished += (_, link) => links.Add(link);
        served = Serve();
        Assert.True(await Commands.TypedAsync(t.App, here, "/upload " + file));
        await served;
        Assert.Equal([place + "files/1.png"], links);
        Assert.Empty(t.App.Uploads.Running);
    });

    [Fact]
    public void Mutes_and_pins_are_the_same_everywhere() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        var config = server.Config("#ants", "#bees", "#cats");
        config.Conversations.AddRange([
            new() { Name = "#ants", IsMuted = true, WasSharedMuted = true }, // Unmuted elsewhere since.
            new() { Name = "#bees", IsPinned = true }, // Pinned here while offline.
            new() { Name = "*status", IsPinned = true },
        ]);
        await using var t = new TestApp(config) { Server = server };
        _ = t.Network.ConnectAsync();
        await server.Accept("message-tags batch draft/metadata-2");
        await server.Expect("METADATA * SUB");
        Assert.Equal(["", "#bees", "#ants", "#cats"], t.Network.Conversations.Select(c => c.Name));
        await server.Send(":s METADATA #cats soju.im/pinned * :1", ":s METADATA #cats soju.im/muted * :1", ":s 770 me soju.im/muted soju.im/pinned :ok");

        // Only what changed here is told, and what changed there is taken.
        Assert.Equal("METADATA #bees SET soju.im/pinned 1", (await server.Expect("METADATA #")).Replace(" :", " ", StringComparison.Ordinal));
        await t.Until(() => t.Conversation("#cats").IsPinned, "#cats pinned");
        Assert.Equal((false, true), (t.Conversation("#ants").IsMuted, t.Conversation("#cats").IsMuted));
        Assert.Equal(["", "#bees", "#cats", "#ants"], t.Network.Conversations.Select(c => c.Name));
        Assert.Contains("pinned", t.Conversation("#cats").Spoken, StringComparison.Ordinal);

        Assert.True(await Commands.TypedAsync(t.App, t.Conversation("#cats"), "/unpin"));
        Assert.Equal("METADATA #cats SET soju.im/pinned 0", (await server.Expect("METADATA #cats")).Replace(" :", " ", StringComparison.Ordinal));
        t.Conversation("#ants").IsMuted = true;
        Assert.Equal("METADATA #ants SET soju.im/muted 1", (await server.Expect("METADATA #ants")).Replace(" :", " ", StringComparison.Ordinal));
        await server.Send(":s METADATA #ants soju.im/muted * :0");
        await t.Until(() => !t.Conversation("#ants").IsMuted, "#ants heard again");
        await server.Send("PING :done");
        await server.Expect("PONG");
        var sent = await server.Rest(t);
        Assert.DoesNotContain(sent, l => l.Contains("*status", StringComparison.Ordinal));
        Assert.Equal(3, sent.Count(l => l.StartsWith("METADATA #", StringComparison.Ordinal)));
    });

    [Fact]
    public void Tab_finishes_file_names() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Directory.CreateDirectory(Path.Combine(_folder, "my pictures"));
        await File.WriteAllTextAsync(Path.Combine(_folder, "my pictures", "tabby.png"), "");
        string? Complete(string text)
        {
            var completion = Completion.Start(t.Network.Server, text, text.Length);
            completion?.Move(1);
            return completion?.Text;
        }

        var end = Path.DirectorySeparatorChar;
        Assert.Equal($"/upload {_folder}{end}my pictures{end}", Complete($"/upload {_folder}{end}my"));
        Assert.Equal($"/upload {_folder}{end}my pictures{end}", Complete($"/upload {_folder}{end}my pic"));
        Assert.Equal($"/upload {_folder}{end}my pictures{end}tabby.png ", Complete($"/upload {_folder}{end}my pictures{end}t"));
        Assert.Null(Complete($"/upload {_folder}{end}nothing{end}"));
    });
}
