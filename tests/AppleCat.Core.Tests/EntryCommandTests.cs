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

namespace AppleCat.Core.Tests;

public class EntryCommandTests
{
    private static Task<bool> Type(TestApp t, string text) => Commands.TypedAsync(t.App, t.Network.Server, text);

    private static string Last(TestApp t) => t.Network.Server.Lines[^1].Text;

    private static string? Complete(TestApp t, string text, int times = 1)
    {
        var completion = Completion.Start(t.Network.Server, text, text.Length);
        for (var i = 0; i < times; i++)
        {
            completion?.Move(1);
        }

        return completion?.Text;
    }

    [Fact]
    public void One_entry_of_a_list_can_be_added_and_removed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var preferences = t.App.Preferences;
        preferences.SpellingWords = ["meow"];
        Assert.True(await Type(t, "/set -add spelling_words purr, hiss"));
        Assert.Equal("Added purr and hiss to spelling_words", Last(t));
        Assert.Contains(t.Listener.Take(), s => s.Contains("Added purr", StringComparison.Ordinal));
        Assert.Equal(["meow", "purr", "hiss"], preferences.SpellingWords);
        Assert.False(await Type(t, "/set -add spelling_words PURR"));
        Assert.Equal("PURR is in spelling_words already", Last(t));
        Assert.True(await Type(t, "/set -remove spelling_words Purr"));
        Assert.False(await Type(t, "/set -remove spelling_words purr"));
        Assert.Equal("purr isn't in spelling_words", Last(t));
        Assert.Equal(["meow", "hiss"], preferences.SpellingWords);

        // These can have spaces.
        Assert.True(await Type(t, "/set -add filters buy this now"));
        Assert.True(await Type(t, "/set -add filters \"*free gold*\""));
        Assert.Equal(["buy this now", "*free gold*"], preferences.Filters);
        Assert.True(await Type(t, "/set -remove filters buy this now"));
        Assert.Equal(["*free gold*"], preferences.Filters);

        Assert.False(await Type(t, "/set -add quit_message hi"));
        Assert.Contains("isn't a list", Last(t), StringComparison.Ordinal);
        Assert.False(await Type(t, "/set -add spelling_words"));
        Assert.False(await Type(t, "/set -remove"));
        Assert.False(await Type(t, "/set -add no_such_thing x"));
    });

    [Fact]
    public void Lists_of_a_network_and_a_conversation_work_in_the_same_way() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var config = t.Network.Config;
        config.OtherNicks = [];
        Assert.True(await Type(t, "/network set -add other_nicks ann_"));
        Assert.True(await Type(t, $"/network set -network \"{t.Network.Title}\" -add other_nicks ann__"));
        Assert.Equal(["ann_", "ann__"], t.Network.Config.OtherNicks);
        Assert.False(await Type(t, "/network set -add other_servers one two three four"));
        Assert.True(await Type(t, "/network set -add other_servers irc2.example.org 6697"));
        Assert.Equal(["irc2.example.org 6697"], t.Network.Config.OtherServers);
        Assert.True(await Type(t, "/network set -remove other_nicks ann_"));
        Assert.Equal(["ann__"], t.Network.Config.OtherNicks);

        var cats = t.Network.Open("#cats", ConversationKind.Channel);
        Assert.True(await Commands.TypedAsync(t.App, cats, "/chanset -add highlight_words lunch time"));
        Assert.True(await Type(t, "/chanset #cats -add highlight_words fish"));
        Assert.Equal(["lunch time", "fish"], cats.MentionWords);
        Assert.True(await Type(t, "/chanset #cats -remove highlight_words lunch time"));
        Assert.Equal(["fish"], cats.MentionWords);
    });

    [Fact]
    public void Tab_goes_through_the_lists_and_what_is_in_them() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        t.App.Preferences.SpellingWords = ["meow", "purr"];
        t.App.Preferences.Filters = ["buy this now"];
        Assert.Equal("/set -add ", Complete(t, "/set -a"));
        Assert.Equal("/set -add spelling_words ", Complete(t, "/set -add spelling_w"));
        Assert.Null(Complete(t, "/set -add quit_mess"));
        Assert.Equal("/set -remove spelling_words purr ", Complete(t, "/set -remove spelling_words ", 2));
        Assert.Equal("/set -remove filters buy this now ", Complete(t, "/set -remove filters "));
        t.Network.Config.OtherNicks = ["ann_"];
        Assert.Equal("/network set -remove other_nicks ann_ ", Complete(t, "/network set -remove other_nicks "));
        t.Network.Config.CommandsOnConnect = ["/msg NickServ identify hunter2", "/join #cats"];
        Assert.Equal("/network set -remove commands /join #cats ", Complete(t, "/network set -remove commands "));
    });

    [Theory]
    [InlineData("/network set -add commands /msg NickServ identify hunter2", true)]
    [InlineData("/network set -network Example commands /msg NickServ identify hunter2", true)]
    [InlineData("/network set -network \"My net\" -add commands /msg NickServ identify hunter2", true)]
    [InlineData("/network set commands /msg NickServ identify hunter2", true)]
    [InlineData("/network set -add commands /join #cats", false)]
    [InlineData("/set -add upload.api_key hunter2", true)]
    [InlineData("/set -add spelling_words purr", false)]
    public void Passwords_in_a_list_are_kept_safe(string text, bool isSecret) => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        Assert.Equal(isSecret, Commands.HasSecret(t.App, t.Network.Server, text));
        if (isSecret && text.Contains("-add commands", StringComparison.Ordinal))
        {
            await Type(t, text);
            Assert.DoesNotContain(t.Network.Server.Lines, l => l.Text.Contains("hunter2", StringComparison.Ordinal));
        }
    });
}
