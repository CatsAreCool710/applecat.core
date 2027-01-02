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

using AppleCat.Irc.Session;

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

    private static async Task<TestApp> WithBouncer(ScriptedServer server, string follows, string[] known, params string[] blocked)
    {
        var config = server.Config("#ants");
        (config.Bouncer, config.BouncerUser, config.BouncerNetwork, config.Blocked) = (BouncerKind.Soju, "me", "libera", [.. known]);
        var t = new TestApp(config) { Server = server };
        t.App.Secrets.Keep(Secrets.Bouncer(config.Id), "pa55");
        _ = t.Network.ConnectAsync();
        await server.Accept("sasl message-tags batch draft/metadata-2", "BOUNCER_NETID=1 ");
        Assert.Contains("soju.im/blocked", await server.Expect("METADATA * SUB"), StringComparison.Ordinal);
        await server.Send([.. blocked.Select(b => $":s METADATA {b} soju.im/blocked * :1"), $":s 770 me {follows} :ok", ":me!u@h JOIN #ants", ":s 353 me = #ants :me ann bob", ":s 366 me #ants :end"]);
        await t.Until(() => t.Network.Find("#ants")?.IsIn == true, "in #ants");
        return t;
    }

    [Fact]
    public void Blocks_people_in_all_programs_through_the_bouncer() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();

        // Cat was unblocked elsewhere since, and ann blocked.
        await using var t = await WithBouncer(server, "soju.im/muted soju.im/pinned soju.im/blocked", ["cat"], "ann");
        var ants = t.Conversation("#ants");
        Assert.True(t.Network.Blocks.IsAvailable);
        Assert.Equal(["ann"], t.Network.Blocks.Nicks);

        await server.Send(":ann!a@h PRIVMSG #ants :hidden one", ":ANN!a@h PRIVMSG me :hidden two", ":ann!a@h NOTICE me :hidden three", ":ann!a@h INVITE me #hidden", ":bob!b@h PRIVMSG #ants :shown", ":ann!a@h PART #ants :gone");
        await t.Until(() => ants.Buffer.Lines.Any(l => l.Text.Contains("gone", StringComparison.Ordinal)), "ann left");
        Assert.DoesNotContain(t.Network.Conversations.SelectMany(c => c.Buffer.Lines), l => l.Text.Contains("hidden", StringComparison.Ordinal));
        Assert.Contains(ants.Buffer.Lines, l => l.Text == "shown");
        Assert.Null(t.Network.Find("ann"));

        Assert.True(await Commands.TypedAsync(t.App, ants, "/ignore -bouncer bob"));
        Assert.Equal("METADATA bob SET soju.im/blocked 1", (await server.Expect("METADATA bob")).Replace(" :", " ", StringComparison.Ordinal));
        Assert.Equal($"bob is blocked on {t.Network.Title}, in all your programs", t.App.Announcer.Last);
        await server.Send(":s METADATA bob soju.im/blocked * :1");
        Assert.True(await Commands.TypedAsync(t.App, ants, "/ignore -bouncer"));
        Assert.Equal("Blocked in all your programs: ann, bob", t.App.Announcer.Last);
        Assert.True(await Commands.TypedAsync(t.App, ants, "/ignore"));
        Assert.Equal("Ignored: ann, blocked in all your programs. bob, blocked in all your programs", t.App.Announcer.Last);

        // The list on this computer is another one.
        Assert.False(t.Network.HasIgnored("bob"));
        Assert.True(await Commands.TypedAsync(t.App, ants, "/unignore bob"));
        Assert.Equal("bob wasn't ignored. bob is blocked in all your programs. /unignore -bouncer bob stops that", t.App.Announcer.Last);
        Assert.True(await Commands.TypedAsync(t.App, ants, "/unignore -bouncer BOB"));
        Assert.Equal("METADATA BOB SET soju.im/blocked 0", (await server.Expect("METADATA BOB")).Replace(" :", " ", StringComparison.Ordinal));
        await server.Send(":s METADATA bob soju.im/blocked * :0");
        await t.Until(() => t.Network.Blocks.Nicks is ["ann"], "bob unblocked");

        // Another program did this.
        await server.Send(":s METADATA ann soju.im/blocked * :0");
        await t.Until(() => t.Network.Blocks.Nicks.Count == 0, "ann unblocked");

        foreach (var (typed, said) in new[] { ("me", "That is you"), ("*!*@host", "The bouncer blocks a nick, not a mask or channel"), ("#ants", "The bouncer blocks a nick, not a mask or channel"), ("bob -all", "-bouncer goes with a nick and nothing else") })
        {
            await Commands.TypedAsync(t.App, ants, "/ignore -bouncer " + typed);
            Assert.Equal(said, t.App.Announcer.Last);
        }
    });

    [Fact]
    public void Blocks_nobody_through_a_bouncer_that_can_not() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();

        // An older one. Who was blocked before must not stay hidden without a way to see it.
        await using var t = await WithBouncer(server, "soju.im/muted soju.im/pinned", ["bob"]);
        var ants = t.Conversation("#ants");
        Assert.False(t.Network.Blocks.IsAvailable);
        Assert.Empty(t.Network.Blocks.Nicks);
        await Commands.TypedAsync(t.App, ants, "/ignore -bouncer bob");
        Assert.Equal($"The bouncer of {t.Network.Title} can't block people", t.App.Announcer.Last);
        Assert.Empty(t.Network.Blocks.Nicks);

        // Without soju in the settings, its list isn't asked for.
        t.Network.Config.Bouncer = BouncerKind.None;
        t.Network.Config.Blocked = ["bob"];
        await server.Send(":bob!b@h PRIVMSG #ants :shown");
        await t.Until(() => ants.Buffer.Lines.Any(l => l.Text == "shown"), "bob is heard");
        await Commands.TypedAsync(t.App, ants, "/unignore -bouncer bob");
        Assert.Equal($"Choose soju as the bouncer in the settings of {t.Network.Title} first", t.App.Announcer.Last);

        await using var plain = new TestApp();
        Assert.Equal($"Only a bouncer can block people for all your programs, and {plain.Network.Title} has none that does", plain.Network.Blocks.WhyNot);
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
