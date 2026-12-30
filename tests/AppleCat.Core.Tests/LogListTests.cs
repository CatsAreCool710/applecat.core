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

using System.IO;

namespace AppleCat.Core.Tests;

/// <summary>Importing several old logs from one list.</summary>
public sealed class LogListTests
{
    [Fact]
    public void A_folder_of_logs_is_read_changed_and_imported() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var folder = Directory.CreateTempSubdirectory("applecat-logs").FullName;
        try
        {
            string Log(string name, params string[] lines)
            {
                var path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllLines(path, lines);
                return path;
            }

            Log("#cats.log", "2019-03-01 10:00:00 <ann> hello", "2019-03-01 10:00:05 <bob> hi");
            Log("notes.txt", "milk", "bread");
            Log("old.txt", "2019-03-02 10:00:00 <ann> what is this from?");
            Log("picture.png", "2019-03-02 10:00:00 <ann> not a log");
            var list = new LogList(t.App);
            Assert.Equal("There are no logs in the list", await list.ImportAsync());

            Assert.Equal("3 logs, 1 ready to import, 1 to say more about, 1 that can't be imported", await list.AddAsync([folder]));
            Assert.Equal(["#cats.log", "notes.txt", "old.txt"], list.Logs.Select(l => Path.GetFileName(l.Path)));
            Assert.StartsWith($"#cats.log: #cats on {t.Network.Title}, 2 lines, ", list.Describe(list.Logs[0]), StringComparison.Ordinal);
            Assert.StartsWith("old.txt: choose the channel or nick. 1 line, ", list.Describe(list.Logs[2]), StringComparison.Ordinal);
            Assert.Equal("In the list already", await list.AddAsync([folder]));

            Assert.StartsWith($"old.txt: #dogs on {t.Network.Title}, 1 line, ", await list.ChangeAsync([list.Logs[2]], new LogChoice(Buffer: "#dogs")), StringComparison.Ordinal);
            list.Remove([list.Logs[1]]);
            Assert.Equal("3 lines added to the history", await list.ImportAsync());
            Assert.Equal($"#cats.log: 2 lines added to #cats on {t.Network.Title}", list.Describe(list.Logs[0]));
            Assert.All(list.Logs, l => Assert.False(l.IsReady || l.IsBusy));
            Assert.Equal("None of the logs can be imported yet", await list.ImportAsync());
            Assert.Equal(["#cats", "#dogs"], (await t.App.KeptAsync()).Select(s => s.Name).Order());

            // The same again adds nothing.
            _ = await list.ChangeAsync(list.Logs, new LogChoice());
            Assert.Equal("0 lines added to the history, 3 lines were there already", await list.ImportAsync());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void A_log_of_several_buffers_becomes_one_for_each() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, ["2019-03-01 10:00:00 #cats <ann> hello", "2019-03-01 10:00:05 #dogs <bob> hi", "2019-03-01 10:00:09 #dogs <bob> ho"]);
            var found = await t.App.LookAtLogAsync(path);
            Assert.Equal(["#cats", "#dogs"], found.Buffers);

            var list = new LogList(t.App);
            Assert.Equal("2 logs, 2 ready to import", await list.AddAsync([path]));
            Assert.Equal(["#cats", "#dogs"], list.Logs.Select(l => l.Found!.Buffer));
            Assert.Equal("3 lines added to the history", await list.ImportAsync());
        }
        finally
        {
            File.Delete(path);
        }
    });

    /// <summary>A link to a folder. Windows lets everyone make only one kind.</summary>
    private static async Task Link(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        await made.StandardOutput.ReadToEndAsync();
        await made.WaitForExitAsync();
        Assert.Equal(0, made.ExitCode);
    }

    [Fact]
    public void Links_in_a_folder_of_logs_are_not_followed() => OneThread.Run(async () =>
    {
        await using var t = new TestApp();
        var root = Directory.CreateTempSubdirectory("applecat-logs").FullName;
        string In(params string[] names) => Path.Combine([root, .. names]);
        try
        {
            foreach (var folder in new[] { In("logs", "2019"), In("elsewhere") })
            {
                Directory.CreateDirectory(folder);
                File.WriteAllLines(Path.Combine(folder, "#cats.log"), ["2019-03-01 10:00:00 <ann> hello"]);
            }

            await Link(In("logs", "2019", "back"), In("logs"));
            await Link(In("logs", "away"), In("elsewhere"));
            await Link(In("chosen"), In("logs"));

            var list = new LogList(t.App);
            await list.AddAsync([In("logs")]);
            Assert.Equal([In("logs", "2019", "#cats.log")], list.Logs.Select(l => l.Path));

            // The folder that the user chose can be a link itself.
            list = new LogList(t.App);
            await list.AddAsync([In("chosen")]);
            Assert.Equal([In("chosen", "2019", "#cats.log")], list.Logs.Select(l => l.Path));
        }
        finally
        {
            // The links first, so that nothing behind them is deleted.
            foreach (var link in new[] { In("logs", "2019", "back"), In("logs", "away"), In("chosen") }.Where(Directory.Exists))
            {
                Directory.Delete(link);
            }

            Directory.Delete(root, recursive: true);
        }
    });
}
