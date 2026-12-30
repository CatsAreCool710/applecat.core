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

using System.IO.Compression;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using AppleCat.Core.Extensions;

namespace AppleCat.Site.Tests;

/// <summary>Write a small site to a folder of its own and read what a browser gets.</summary>
public sealed class SiteTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("applecat-site-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Site => Path.Combine(_folder, "site");

    private IDocument Read(string file) => new HtmlParser().ParseDocument(File.ReadAllText(Path.Combine(Site, file)));

    private void Scripts()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "scripts")).FullName;
        void Add(string name, string about)
        {
            var file = Path.Combine(folder, name + ".js");
            File.WriteAllText(file, "// A game\n// @version 1.0.0\n" + about);
            ExtensionPackage.OfScript(file).Save(Path.Combine(folder, name + ExtensionPackage.Ending));
        }

        Add("tally", "// @kind library\n// @group For script writers");
        Add("guess", "// @group Channel games\n// @uses Tally 1.0.0");
        CatalogPages.Write("scripts", folder, Path.Combine(Site, "scripts"));
    }

    [Fact]
    public void A_script_tells_which_library_it_needs_and_links_to_it()
    {
        Scripts();
        using var page = Read("scripts/guess/index.html");
        var body = page.QuerySelector("main")!;
        Assert.Contains("Needs the library", body.TextContent, StringComparison.Ordinal);
        Assert.Contains("1.0.0", body.QuerySelectorAll("li").Single(l => l.TextContent.Contains("Needs the library", StringComparison.Ordinal)).TextContent, StringComparison.Ordinal);
        Assert.NotNull(body.QuerySelector("a[href='../tally/']"));
        Assert.DoesNotContain("nothing besides AppleCat", body.TextContent, StringComparison.Ordinal);
        Assert.Contains("installs the library", body.TextContent, StringComparison.Ordinal);
    }

    private void Plugins()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "plugins")).FullName;
        using (var zip = ZipFile.Open(Path.Combine(folder, "write" + ExtensionPackage.Ending), ZipArchiveMode.Create))
        {
            // The catalog only reads the description.
            using (var stub = zip.CreateEntry("write.dll").Open())
            {
                stub.WriteByte(1);
            }

            using var output = zip.CreateEntry("package.json").Open();
            output.Write(Encoding.UTF8.GetBytes("""{"kind":"plugin","name":"write","version":"1.0","group":"Writing and sending"}"""));
        }

        CatalogPages.Write("plugins", folder, Path.Combine(Site, "plugins"));
    }

    [Fact]
    public void The_category_example_finds_an_item_on_the_page()
    {
        Plugins();
        Scripts();
        using var plugins = Read("plugins/index.html");
        using var scripts = Read("scripts/index.html");
        Assert.Contains("/plugin find -category writing_and_sending", plugins.Body!.TextContent, StringComparison.Ordinal);
        Assert.Contains("/script find -category channel_games", scripts.Body!.TextContent, StringComparison.Ordinal);
    }
}
