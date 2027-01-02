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

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AppleCat.Irc.Protocol;

namespace AppleCat.Core;

/// <summary>
/// What helps to find a fault, for sending to whoever looks into it. It has no messages, passwords,
/// nicks, channels or names of networks, and texts of the user are left out of the settings.
/// </summary>
public static partial class DebugReport
{
    private const int MostErrors = 20_000;

    /// <summary>Makes the report. <paramref name="more"/> is what the program itself knows, such as the screen reader.</summary>
    public static string Of(ChatApp app, params IEnumerable<string> more)
    {
        ArgumentNullException.ThrowIfNull(app);
        List<string> report =
        [
            $"AppleCat {ChatApp.Version}", $"{RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}", RuntimeInformation.FrameworkDescription, .. more,
        ];
        report.AddRange(["", "Speech and sounds", .. app.Hearing.Now()]);
        report.AddRange(["", "Networks"]);
        foreach (var (index, network) in app.Networks.Index())
        {
            var c = network.Config;

            // The first word is the server's own name.
            var program = network.ServerSoftware is { Length: > 0 } known ? ", " + known : "";
            report.Add($"{index + 1}: {network.State}{program}, bouncer {c.Bouncer}, {(c.UseTls ? "TLS" : "no encryption")}, login {c.Login}"
                + $"{(network.UsesProxy ? $", proxy {(c.ProxyUse == ProxyUse.On ? c.ProxyKind : app.Preferences.ProxyKind)}" : "")}, {Wording.Count(network.Conversations.Count - 1, "buffer", "buffers")}");
            if (network.Capabilities.Count > 0)
            {
                report.Add("   " + string.Join(' ', network.Capabilities));
            }
        }

        report.AddRange(["", "Changed settings"]);
        var usual = new Preferences();
        foreach (var option in Needs.In(app, Options.Program.AddRange(app.SystemSettings)))
        {
            var now = option.Read(app.Preferences);
            if (now != option.Read(usual))
            {
                var isPlain = option.IsSwitch || option.IsNumber || option.Choices.Contains(now, StringComparer.OrdinalIgnoreCase);
                report.Add($"{option.Name}: {(isPlain ? now : "changed")}");
            }
        }

        report.AddRange(["", "Scripts and plugins"]);
        foreach (var extension in app.Extensions.Loaded)
        {
            report.Add($"{extension.Name} {app.Extensions.InfoOf(extension.Name, extension.IsPlugin).Version}, {(extension.IsPlugin ? "plugin" : "script")}".Replace(" ,", ",", StringComparison.Ordinal));
        }

        report.AddRange(["", "Latest errors", Hide(app, ErrorLog.Latest(MostErrors))]);
        return string.Join(Environment.NewLine, report);
    }

    /// <summary>Takes out what is about the user: their folder, addresses, and the names from their networks.</summary>
    private static string Hide(ChatApp app, string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3)
        {
            text = text.Replace(home, "~", StringComparison.OrdinalIgnoreCase);
        }

        text = string.Join('\n', text.Split('\n').Select(l => WithoutSecrets(app, l)));
        var p = app.Preferences;
        text = Without(text, app.Networks.SelectMany(n => (IEnumerable<string>)[n.Config.Name, n.Config.Host, n.Config.Nick, n.Nick, n.Config.Account, n.Config.BouncerUser,
                n.Config.RealName, n.Config.UserName, n.Config.AwayNick, n.Config.ProxyHost, n.Config.ProxyUser, .. n.Config.OtherNicks, .. n.Config.Servers.Select(s => s.Host),
                .. n.Conversations.Select(c => c.Name), .. n.Config.Channels.Select(c => c.Name)])
            .Concat([Environment.UserName, p.UsualNick, p.AwayNick, p.ProxyHost, p.ProxyUser, .. p.AlternateNicks.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)]));

        // People can be called like anything in the program, so the lines that only say where in it an error was stay as they are.
        var people = app.Networks.SelectMany(n => n.Config.Friends.Concat(n.Config.Known).Concat(n.Conversations.SelectMany(c => c.People.Select(m => m.Nick)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        text = string.Join('\n', text.Split('\n').Select(l => l.StartsWith("   at ", StringComparison.Ordinal) ? l : Without(l, people)));
        return Address().Replace(text, "…");
    }

    /// <summary>Takes out names, but none of one or two letters, which would take pieces out of every sentence.</summary>
    private static string Without(string text, IEnumerable<string?> names)
    {
        foreach (var name in names.OfType<string>().Where(n => n.Length > 2 && text.Contains(n, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList())
        {
            text = Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "…", RegexOptions.IgnoreCase);
        }

        return text;
    }

    /// <summary>An error can have a line for the server in it, which can have a password in it.</summary>
    private static string WithoutSecrets(ChatApp app, string line)
    {
        foreach (var (service, isBitlBee) in app.Networks.Select(n => (n.NickServName, n.IsBitlBee)).Append(("NickServ", false)).Distinct())
        {
            foreach (var at in Command().Matches(line).Select(m => m.Index))
            {
                var rest = LineRedactor.Redact(line[at..], service, isBitlBee);
                if (rest != line[at..])
                {
                    line = line[..at] + rest;
                    break;
                }
            }
        }

        return line;
    }

    /// <summary>Where a line for a server can begin, whose commands are in capitals.</summary>
    [GeneratedRegex(@"(?<![\w])[A-Z][A-Z0-9]+(?= )")]
    private static partial Regex Command();

    [GeneratedRegex(@"\b\d{1,3}(\.\d{1,3}){3}\b|\[[0-9a-f:]{4,}\]|\b[\w.+-]+@[\w-]+(\.[\w-]+)+\b", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
}
