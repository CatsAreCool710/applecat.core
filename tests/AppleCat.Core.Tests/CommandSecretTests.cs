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

using System.Text.RegularExpressions;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>Whatever command takes a password, it is kept with the passwords, and not with the settings.</summary>
public sealed partial class CommandSecretTests
{
    /// <summary>Each command whose usage speaks of a password or key, filled in. None where another kind of key is meant.</summary>
    private static readonly Dictionary<string, string[]> _filled = new(StringComparer.OrdinalIgnoreCase)
    {
        ["join"] = ["#a hunter2", "#a,#b hunter2"],
        ["connect"] = ["irc.example.org 6697 hunter2", "irc.example.org +6697 hunter2", "-tls irc.example.org 6697 hunter2", "irc.example.org hunter2", "localhost 6667 hunter2", "::1 6667 hunter2"],
        ["login"] = ["ann hunter2"],
        ["bouncer"] = ["add znc.example.org 6697 hunter2", "login libera ann hunter2", "user add bob hunter2"],
        ["setkey"] = ["#a hunter2", "hunter2"],
        ["otr"] = ["auth hunter2", "authq what? hunter2"],
        ["network"] = ["add -sasl_password hunter2 Net irc.example.org", "modify -bouncer_password hunter2 Net", "register -password hunter2 ann"],
        ["server"] = ["irc.example.org 6697 hunter2", "add irc.example.org 6697 hunter2", "modify irc.example.org 6697 hunter2"],
        ["channel"] = ["add #a Net hunter2", "modify #a Net hunter2"],
        ["register"] = ["ann ann@example.org hunter2"],
        ["oper"] = ["ann hunter2"],
        ["die"] = ["hunter2"],
        ["restart"] = ["hunter2"],
        ["backup"] = ["create -password hunter2", "restore -password hunter2 -yes x.zip"],
        ["export"] = ["-all -password hunter2"],
        ["metadata"] = [],
        ["bind"] = [],
        ["unbind"] = [],
    };

    [Fact]
    public void Every_command_that_takes_a_password_is_known_to_have_one()
    {
        var asking = Commands.All.Where(c => Secret().IsMatch(c.Usage)).ToList();
        Assert.True(asking.Count > 10);
        Assert.DoesNotContain(asking.Select(c => c.Name), n => !_filled.ContainsKey(n));
        Assert.DoesNotContain(asking.SelectMany(c => _filled[c.Name].SelectMany(f => c.Aliases.Prepend(c.Name).Select(n => $"/{n} {f}"))), l => !Commands.HasSecret(l));
    }

    [Theory]
    [InlineData("/CONNECT irc.example.org 6697 hunter2")]
    [InlineData("connect  irc.example.org  6697  hunter2")]
    [InlineData("/^connect irc.example.org 6697 hunter2")]
    [InlineData("/echo hello; /connect irc.example.org 6697 hunter2")]
    [InlineData("/timer again 1 10 /connect irc.example.org 6697 hunter2")]
    [InlineData("/connect -password hunter2 irc.example.org")]
    public void Connect_in_other_words_too(string line) => Assert.True(Commands.HasSecret(line));

    [Theory]
    [InlineData("/bitlbee set password hunter2")]
    [InlineData("/bitlbee account 0 set password hunter2")]
    [InlineData("/bitlbee identify hunter2")]
    [InlineData("/msg root identify hunter2")]
    [InlineData("/msg &bitlbee account add jabber ann@example.org hunter2")]
    [InlineData("/query root set password hunter2")]
    public void What_BitlBee_is_told_before_its_network_is_known(string line) => Assert.True(Commands.HasSecret(line));

    [Theory]
    [InlineData("/connect")]
    [InlineData("/connect Libera")]
    [InlineData("/connect My Home Net")]
    [InlineData("/connect irc.example.org")]
    [InlineData("/connect irc.example.org 6697")]
    [InlineData("/connect irc.example.org +6697")]
    public void Connect_without_a_password_stays_readable(string line) => Assert.False(Commands.HasSecret(line));

    [Fact]
    public void An_alias_and_a_key_with_it_move_to_the_passwords() => OneThread.Run(async () =>
    {
        const string Line = "/connect irc.example.org 6697 hunter2";
        await using var t = new TestApp();
        t.App.Settings.Aliases["home"] = Line;
        t.App.Preferences.CommandKeys["Ctrl+Shift+F9"] = Line;

        // Also those from before go there when the settings are saved the next time.
        var safe = t.App.WithoutSecrets();
        Assert.DoesNotContain("home", safe.Aliases.Keys);
        Assert.Empty(safe.Preferences.CommandKeys);
        Assert.Equal("home " + Line, t.Secrets.Find(Secrets.Aliases));
        Assert.Equal("Ctrl+Shift+F9\t" + Line, t.Secrets.Find(Secrets.CommandKeys));

        await using var next = new TestApp(settings: safe, secrets: t.Secrets);
        await next.App.StartAsync();
        Assert.Equal((Line, Line), (next.App.Settings.Aliases["home"], next.App.Preferences.CommandKeys["Ctrl+Shift+F9"]));
    });

    [GeneratedRegex("PASSWORD|KEY|SECRET")]
    private static partial Regex Secret();
}
