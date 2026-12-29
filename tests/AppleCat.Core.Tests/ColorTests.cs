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

using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using AppleCat.Core;
using AppleCat.Irc.Session;
using AppleCat.Irc.Text;

namespace AppleCat.Core.Tests;

public sealed class ColorTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-colors-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("#FFFFFF", "#101010")]
    [InlineData("#101010", "#F0F0F0")]
    [InlineData("#808080", "#FFFF00")]
    public void Text_can_be_read_whatever_is_chosen_for_the_selection(string background, string selected)
    {
        foreach (var isStrong in new[] { false, true })
        {
            var p = new Preferences { HasHighContrast = isStrong };
            Assert.Null(ChatColors.Set(p, "background", background));
            Assert.Null(ChatColors.Set(p, "selected", selected));
            var enough = isStrong && background != "#808080" ? ReadableColors.Strong : ReadableColors.Enough;
            var c = WindowColors.Of(p, isSystemDark: false);
            Assert.True(ReadableColors.Contrast(c.Text, c.Back) >= enough, "text");
            Assert.True(ReadableColors.Contrast(c.Text, c.Selected) >= enough, "selected");
        }
    }

    [Fact]
    public void Text_can_be_read_in_every_theme()
    {
        foreach (var theme in ColorThemes.Own.Append(null))
        {
            foreach (var (choice, isStrong) in new[] { (ThemeChoice.Light, false), (ThemeChoice.Dark, false), (ThemeChoice.Light, true), (ThemeChoice.Dark, true) })
            {
                var p = new Preferences { Theme = choice, HasHighContrast = isStrong, ColorTheme = theme };
                var enough = isStrong ? ReadableColors.Strong : ReadableColors.Enough;
                var c = WindowColors.Of(p, isSystemDark: false);
                var what = $"{theme?.Name} {choice} {isStrong}";
                Assert.True(ReadableColors.Contrast(c.Text, c.Back) >= enough, what);
                Assert.True(ReadableColors.Contrast(c.Text, c.Selected) >= enough, what + " selected");
                Assert.True(ReadableColors.Contrast(c.Dim, c.Selected) >= enough, what + " dim");
                Assert.True(ReadableColors.Contrast(c.AccentText, c.Accent) >= enough, what + " accent");
                Assert.All(ChatColors.All, color => Assert.True(ReadableColors.Contrast(ChatColors.Of(p, color, c.IsDark, c.Selected), c.Selected) >= enough, $"{what} {color.Name}"));
                Assert.Equal(theme?.IsDark ?? choice == ThemeChoice.Dark, c.IsDark);
            }

            Assert.All(theme?.Colors.Keys ?? Enumerable.Empty<string>(), name => Assert.Contains(ChatColors.Every, color => color.Name == name));
        }

        Assert.Equal(ChatColors.Every.Length, ChatColors.Every.Select(c => c.Name).Distinct().Count());
    }

    [Fact]
    public void The_users_colors_come_before_those_of_the_theme()
    {
        var p = new Preferences { ColorTheme = ColorThemes.Find(_folder, "midnight") };
        Assert.True(WindowColors.Of(p, false).IsDark);
        Assert.Equal(Rgb.From(0x0F1626), WindowColors.Of(p, false).Back);
        Assert.Null(ChatColors.Set(p, "background", "#FFFFF0"));
        Assert.Null(ChatColors.Set(p, "irc4", "#FF6060"));
        Assert.False(WindowColors.Of(p, true).IsDark);
        Assert.Equal(Rgb.From(0xFF6060), ChatColors.Of(p, TextColor.Numbered(4)));
        Assert.Equal(Rgb.From(0xFF0000), ChatColors.Of(p, TextColor.Numbered(52)));
        Assert.Equal(Rgb.From(0x123456), ChatColors.Of(p, TextColor.Exact(0x123456)));

        // A yellow accent can't be read on white, so it is made darker.
        Assert.Null(ChatColors.Set(p, "accent", "yellow"));
        var c = WindowColors.Of(p, false);
        Assert.True(ReadableColors.Contrast(c.Accent, c.Back) >= ReadableColors.Enough);
        Assert.Equal("Midnight", p.Copy().ColorTheme?.Name);
    }

    [Fact]
    public void Themes_are_chosen_kept_and_given_to_others() => OneThread.Run(async () =>
    {
        await using var t = new TestApp(folder: _folder);
        t.App.Current = t.Network.Server;
        Task<bool> Type(string line) => Commands.TypedAsync(t.App, t.Network.Server, line);
        Assert.True(await Type("/colortheme paper"));
        Assert.Equal("Paper", t.App.Preferences.ColorTheme?.Name);
        Assert.True(await Type("/set color.accent #336699"));
        Assert.False(await Type("/colortheme save Paper"));
        Assert.True(await Type("/colortheme save My: own?"));
        var file = Path.Combine(_folder, "given.json");
        Assert.True(await Type($"/colortheme export My: own? {file}"));
        Assert.False(await Type($"/colortheme export My: own? {file}"));
        Assert.True(await Type("/colortheme remove my: own?"));
        Assert.False(await Type("/colortheme My: own?"));
        Assert.True(await Type("/colortheme default"));
        Assert.Null(t.App.Preferences.ColorTheme);

        Assert.True(await Type($"/colortheme add \"{file}\""));
        var added = t.App.Preferences.ColorTheme!;
        Assert.Equal(("My: own?", "me", false, "#336699", "#FAF4E8"), (added.Name, added.Author, added.IsDark, added.Colors["accent"], added.Colors["background"]));
        Assert.False(await Type("/colortheme remove Paper"));
        Assert.False(await Type("/colortheme nothing"));
        Assert.True(await Type("/colortheme remove My: own?"));
        Assert.Null(t.App.Preferences.ColorTheme);

        // What isn't a theme is refused, and what is wrong in one is left out.
        await File.WriteAllTextAsync(file, "[1, 2]", TestContext.Current.CancellationToken);
        Assert.False(await Type($"/colortheme add {file}"));
        await File.WriteAllTextAsync(file, """{"name":"Od\u0002d","author":null,"colors":{"text":"red","accent":"nothing","unknown":"red","link":null}}""", TestContext.Current.CancellationToken);
        Assert.True(await Type($"/colortheme add {file}"));
        Assert.Equal(["text"], t.App.Preferences.ColorTheme!.Colors.Keys);
        Assert.Equal("Odd", t.App.Preferences.ColorTheme.Name);
        Assert.True(await Type("/colors all"));
        Assert.Equal(99, t.Network.Server.Lines.Count(l => l.Text.Contains('\u0003', StringComparison.Ordinal)));
    });

    [Fact]
    public void Every_color_has_a_name_of_its_own()
    {
        Assert.Equal(99, ColorNames.All.Distinct().Count());
        Assert.Equal(["Red", "Very dark red", "Bright red", "Pale rose"], new[] { 4, 16, 52, 87 }.Select(n => ColorNames.All[n]));
        Assert.Equal("04,12", ColorNames.Code(4, 12));
        Assert.Equal("FF8800", ColorNames.Code(Rgb.From(0xFF8800)));
    }

    [Theory]
    [InlineData("this is *bold* text", "this is |*bold*:b| text")]
    [InlineData("(_so_), *good*! *very good* /so/", "(|_so_:u|), |*good*:b|! *very good* /so/")]
    [InlineData("*very good* it's *a /b/ c* /x/", "|*very good*:b| it's |*a /b/ c*:b| |/x/:i", "im")]
    [InlineData("/usr/bin /home/.config /etc/, /a b/c/", "/usr/bin /home/.config |/etc/:i|, /a b/c/", "im")]
    [InlineData("a_name_like_this 2*3*4 https://x.org/_a_ ** __ *- -* * a *", "a_name_like_this 2*3*4 https://x.org/_a_ ** __ *- -* * a *", "im")]
    [InlineData("*a\u001db*", "|*a:b||b*:bi")]
    [InlineData("\u000304,1*a*\u0003, 5", "|a:b04,01|, 5", "r")]
    [InlineData("_ann_ is _here_, *so* it is", "_ann_ is |here:u|, |so:b| it is", "r")]
    public void Typed_signs_can_be_shown_as_what_they_mean(string text, string shown, string choices = "")
    {
        static string Of(TextSpan s) => s.Text + (s.Style == default ? "" : ":" + (s.Style.Bold ? "b" : "") + (s.Style.Italic ? "i" : "") + (s.Style.Underline ? "u" : ""))
            + (s.Style is { Foreground: { } f, Background: { } b } ? $"{f.Value:00},{b.Value:00}" : "");
        var p = new Preferences { HasEmphasisItalics = choices.Contains('i', StringComparison.Ordinal), HasEmphasisOfWords = choices.Contains('m', StringComparison.Ordinal), ReplacesEmphasis = choices.Contains('r', StringComparison.Ordinal) };
        var made = Emphasis.Apply(text, p, n => n == "_ann_");
        Assert.Equal(shown.Replace("|", "", StringComparison.Ordinal), string.Concat(FormattedText.Parse(made).Select(Of)));
        if (!p.ReplacesEmphasis)
        {
            Assert.Equal(FormattedText.Strip(text), FormattedText.Strip(made));
        }

        p.ShowsEmphasis = false;
        Assert.Same(text, Emphasis.Apply(text, p));
    }

    [Fact]
    public void Signs_that_are_not_shown_are_not_spoken_either() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.Network.Handle(new MessageEvent { Sender = new("ann", "u", "h"), Conversation = "#a", Text = "it is *so* good", Kind = MessageKind.Message, Time = DateTimeOffset.UtcNow });
        var here = t.Conversation("#a");
        var line = here.Lines[^1];
        Assert.EndsWith("it is *so* good", line.Listed, StringComparison.Ordinal);
        Assert.True(await Commands.TypedAsync(t.App, here, "/set emphasis_replace on"));
        Assert.Equal("it is so good", line.ShownPlainText);
        Assert.EndsWith("it is so good", line.Listed, StringComparison.Ordinal);
        Assert.Equal("it is *so* good", line.Text);
    });

    [Fact]
    public void Pictures_of_people_are_only_asked_for_when_that_is_on() => OneThread.Run(async () =>
    {
        var site = new Site();
        await using var t = new TestApp();
        t.App.LinkPreviews = new(t.App) { Handler = site };
        var came = 0;
        t.App.Avatars.Came += _ => came++;
        t.Network.Profiles.Handle(new MetadataEvent("ann", "avatar", "https://pictures.test/{size}/ann.png"));
        t.Network.Profiles.Handle(new MetadataEvent("bob", "avatar", "https://10.0.0.1/bob.png"));
        Assert.True(t.App.Avatars.Of(t.Network, "ann").IsEmpty);
        Assert.Empty(site.Asked);

        t.App.Preferences.ShowsAvatars = true;
        Assert.True(t.App.Avatars.Of(t.Network, "ann").IsEmpty);
        await t.Until(() => came == 1, "the picture");
        Assert.Equal([0xFF, 0xD8, 0xFF], t.App.Avatars.Of(t.Network, "ANN").ToArray());
        Assert.True(t.App.Avatars.Of(t.Network, "bob").IsEmpty);
        Assert.True(t.App.Avatars.Of(t.Network, "cat").IsEmpty);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(["https://pictures.test/64/ann.png"], site.Asked);
    });

    [Fact]
    public void Pointing_at_a_nick_tells_what_is_known() => OneThread.Run(async () =>
    {
        using var server = new ScriptedServer();
        await using var t = new TestApp(server.Config("#a", "#b")) { Server = server };
        await t.App.StartAsync();
        await server.Accept();
        foreach (var channel in new[] { "#a", "#b" })
        {
            await server.Send($":me!u@h JOIN {channel}", $":s 353 me = {channel} :@me", $":s 366 me {channel} :End", $":ann!cat@home.example JOIN {channel}", $":s MODE {channel} +o ann");
        }

        await server.Send(":ann!cat@home.example PRIVMSG #a :hi");
        await t.Until(() => t.Network.Find("#b")?.People.Count == 2 && t.Network.Find("#a")?.Lines.Any(l => l.Text == "hi") == true, "both channels");
        t.Network.Profiles.Handle(new MetadataEvent("ann", "pronouns", "she/her"));
        t.Network.Profiles.Handle(new MetadataEvent("ann", "avatar", "https://pictures.test/ann.png"));
        Assert.Equal(["ann, op", "Pronouns: she/her", "Address: cat@home.example", "Also in: #b"], NickCard.Of(t.Network.Find("#a")!, "ANN"));
        Assert.Equal(["nobody"], NickCard.Of(t.Network.Find("#a")!, "nobody"));
    });

    private sealed class Site : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!.AbsoluteUri);
            var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xD8, 0xFF]), RequestMessage = request };
            answer.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return Task.FromResult(answer);
        }
    }
}
