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
using System.Text.Json;

namespace AppleCat.Core.Extensions;

/// <summary>A script or plugin that can be had from AppleCat's site.</summary>
/// <param name="Info">What it says about itself.</param>
/// <param name="Uses">What a script uses outside AppleCat.</param>
/// <param name="Size">How many bytes its package has.</param>
/// <param name="Sha256">The SHA-256 of its package, in hexadecimal.</param>
public sealed record CatalogItem(ExtensionInfo Info, ImmutableArray<string> Uses, long Size, string Sha256);

/// <summary>The list of one kind, as it is on the site in index.json.</summary>
public sealed record CatalogIndex(ImmutableArray<CatalogItem> Items)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Write() => JsonSerializer.Serialize(this, _json);

    internal static CatalogIndex Read(string json) => JsonSerializer.Deserialize<CatalogIndex>(json, _json) is { Items.IsDefault: false } index ? index
        : throw new JsonException("There is no list in it.");
}

/// <summary>
/// The scripts and plugins on AppleCat's site: finds, installs and updates them. The site is asked when
/// the user wants to see them, and once a day for newer ones if something is installed and that is on.
/// </summary>
public sealed class Catalog(ChatApp app) : IDisposable
{
    /// <summary>The site, with a folder for each kind.</summary>
    public static Uri Site { get; } = new("https://dev.terrible.fail/applecat/");

    private const long MostBytes = 200 << 20;
    private const int LongestList = 4 << 20;

    private readonly CancellationTokenSource _ending = new();
    private HttpClient? _web;
    private string _told = "";
    private bool _isChecking;
    private bool _isComparing;
    private DateTimeOffset _retryAt;

    /// <summary>What was on the site for this system and kind of AppleCat when it was last asked, scripts first, in order of their names.</summary>
    public ImmutableArray<CatalogItem> Items { get; private set; } = [];

    /// <summary>What is on the site for other systems, or for the other version of AppleCat, to say so when someone wants it here.</summary>
    public ImmutableArray<CatalogItem> Elsewhere { get; private set; } = [];

    /// <summary>The list or what is newer in it may have changed.</summary>
    public event Action? Changed;

    /// <summary>Those that are installed here in an older version, just as the site gave it. Libraries come first, for the scripts that need the newer one.</summary>
    public IReadOnlyList<CatalogItem> Updates => [.. Items.Where(i => IsUpdate(i) && app.Extensions.WhyAsk(i.Info, isSure: false) is null).OrderByDescending(i => i.Info.IsLibrary)];

    /// <summary>Those with an update that takes the place of something that the user made or changed, so each needs a yes of its own. See <see cref="WhyAsk(CatalogItem)"/>.</summary>
    public IReadOnlyList<CatalogItem> UpdatesToAsk => [.. Items.Where(i => IsUpdate(i) && app.Extensions.WhyAsk(i.Info, isSure: false) is not null).OrderByDescending(i => i.Info.IsLibrary)];

    /// <summary>
    /// What to ask before one from the site takes the place of something that the user made or changed: why, and where the
    /// files are kept. Null when nothing of theirs would be replaced. <see cref="InstallAsync(CatalogItem, bool, bool, CancellationToken)"/>
    /// refuses it unless it is told that they agreed.
    /// </summary>
    public string? WhyAsk(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return app.Extensions.Question(item.Info);
    }

    /// <summary>What to ask before a library from a file takes the place of one that others use, or null.</summary>
    public string? WhyAsk(ExtensionPackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        return app.Extensions.Question(package);
    }

    /// <summary>The version of it that is installed, empty when it says none, or null when it isn't installed.</summary>
    public string? VersionHere(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var (name, isPlugin) = (item.Info.Name, item.Info.IsPlugin);
        return app.Extensions.Available(isPlugin).FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } known
            ? app.Extensions.InfoOf(known, isPlugin).Version : null;
    }

    /// <summary>Whether the site has a newer version of what is here. One of the user's own that is only called the same has none.</summary>
    public bool IsUpdate(CatalogItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return VersionHere(item) is { } here && ProgramVersion.IsNewer(item.Info.Version, here) && app.Extensions.WhyNot(item.Info) is null && app.Extensions.IsOfSite(item.Info);
    }

    /// <summary>What an update brings: the changes since the version that is here, the newest first. None when there is no update.</summary>
    public IReadOnlyList<ExtensionChange> News(CatalogItem item) =>
        IsUpdate(item) ? ExtensionChange.For(item.Info.Changes.Where(c => ProgramVersion.IsNewer(c.Version, VersionHere(item)!)), app.Kind) : [];

    public CatalogItem? Find(string name, bool isPlugin) =>
        Items.FirstOrDefault(i => i.Info.IsPlugin == isPlugin && i.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>One that is on the site and doesn't work here, or null.</summary>
    public CatalogItem? FindElsewhere(string name, bool isPlugin) =>
        Elsewhere.FirstOrDefault(i => i.Info.IsPlugin == isPlugin && i.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Where the page about one is.</summary>
    public static Uri PageOf(ExtensionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        return new(Site, $"{info.Kind}s/{info.Name}/");
    }

    /// <summary>Asks the site what there is. Returns what went wrong, or null.</summary>
    public async Task<string?> RefreshAsync(CancellationToken stop = default)
    {
        _web ??= Download.Client(app.Web);
        try
        {
            var lists = await Task.WhenAll(ListAsync("script", stop), ListAsync("plugin", stop));
            var libraries = lists[0].Where(i => i.Info.IsLibrary).ToDictionary(i => i.Info.Name, StringComparer.OrdinalIgnoreCase);

            // What its libraries do, a script does.
            var all = lists.SelectMany(l => l).Select(i => i with { Uses = [.. i.Uses.Union(i.Info.Libraries.SelectMany(l => libraries.GetValueOrDefault(l.Name)?.Uses ?? [])).Order(StringComparer.Ordinal)] }).ToLookup(i => i.Info.WorksHere && i.Info.WorksIn(app.Kind));
            (Items, Elsewhere) = ([.. all[true]], [.. all[false]]);
            app.Settings.CatalogCheckedAt = app.Clock.GetUtcNow();
            app.Settings.CatalogTrouble.Worked();
            app.SaveSoon();
            Changed?.Invoke();
            _ = CompareAsync();
            return null;
        }
        catch (Exception e) when (Download.IsTrouble(e))
        {
            return "The list of scripts and plugins can't be had: " + Download.WordsOf(e);
        }
    }

    private async Task<IEnumerable<CatalogItem>> ListAsync(string kind, CancellationToken stop)
    {
        // The client's own limit ends with the headers.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token, stop);
        limit.CancelAfter(TimeSpan.FromMinutes(1));
        using var answer = await _web!.GetAsync(new Uri(Site, kind + "s/index.json"), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        answer.EnsureSuccessStatusCode();
        await answer.Content.LoadIntoBufferAsync(LongestList, limit.Token);

        // Whoever could change the site still can't reach another folder with a name, or hide the rest with a long text.
        return CatalogIndex.Read(await WebText.ReadAsync(answer.Content, limit.Token)).Items
            .Where(i => i is { Info: not null, Sha256: not null, Size: > 0 and <= MostBytes } && i.Info.Kind == kind)
            .Select(i => i with { Info = ExtensionInfo.Tidy(i.Info), Uses = i.Uses.IsDefault ? [] : i.Uses })
            .Where(i => ExtensionInfo.IsName(i.Info.Name))
            .OrderBy(i => i.Info.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Gets one from the site and installs it. One that wasn't there is loaded if <paramref name="loads"/>,
    /// and an update when the old one was. Returns what went wrong, or null.
    /// </summary>
    /// <param name="replaces">The user was asked what <see cref="WhyAsk(CatalogItem)"/> says, and agreed.</param>
    /// <param name="stop">Until everything is here, this stops it, and nothing is installed.</param>
    public async Task<string?> InstallAsync(CatalogItem item, bool loads, bool replaces = false, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if ((app.Extensions.WhyNot(item.Info) ?? (replaces ? null : app.Extensions.Refusal(item.Info))) is { } problem)
        {
            return problem;
        }

        try
        {
            return await InstallAsync(await GetAsync(item, stop), loads, replaces, stop);
        }
        catch (Exception e) when (Download.IsTrouble(e))
        {
            return stop.IsCancellationRequested ? Canceled : $"{item.Info.Name} can't be had: {Download.WordsOf(e)}";
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Installs a package, also one from a file, with the libraries that it needs and that aren't here.
    /// All of them are got before anything changes. Returns what went wrong, or null.
    /// </summary>
    /// <param name="replaces">The user was asked and agreed, as above.</param>
    /// <param name="stop">Until everything is here, this stops it, and nothing is installed.</param>
    public async Task<string?> InstallAsync(ExtensionPackage package, bool loads, bool replaces = false, CancellationToken stop = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        var (all, name) = (app.Extensions, package.Info.Name);
        if (all.WhyNot(package) is { } problem)
        {
            return problem;
        }

        var libraries = new List<ExtensionPackage>();
        foreach (var need in package.Info.Libraries.Where(l => all.WhyNoLibrary(l) is not null))
        {
            if (Find(need.Name, isPlugin: false) is null && await RefreshAsync(stop) is { } unreachable)
            {
                return stop.IsCancellationRequested ? Canceled : $"{name} needs the library {need}. {unreachable}";
            }

            if ((Find(need.Name, isPlugin: false) ?? FindElsewhere(need.Name, isPlugin: false)) is not { Info.IsLibrary: true } item)
            {
                return $"{name} needs the library {need}, which isn't on AppleCat's site";
            }

            if (need.Version.Length > 0 && !ProgramVersion.IsAtLeast(item.Info.Version, need.Version))
            {
                return $"{name} needs the library {need}, and AppleCat's site has only {(item.Info.Version.Length > 0 ? item.Info.Version : "one without a version")}";
            }

            if ((all.WhyNot(item.Info) ?? all.Refusal(item.Info)) is { } why)
            {
                return $"{name} needs the library {need}. {why}";
            }

            try
            {
                libraries.Add(await GetAsync(item, stop));
            }
            catch (Exception e) when (Download.IsTrouble(e))
            {
                return stop.IsCancellationRequested ? Canceled : $"{name} needs the library {need}, which can't be had: {Download.WordsOf(e)}";
            }
        }

        // The last moment when it can be stopped. What comes now is done in one go.
        return stop.IsCancellationRequested || _ending.IsCancellationRequested ? Canceled : await all.InstallAsync(package, loads, libraries, replaces);
    }

    private const string Canceled = "Canceled. Nothing was installed";

    private async Task<ExtensionPackage> GetAsync(CatalogItem item, CancellationToken stop)
    {
        _web ??= Download.Client(app.Web);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token, stop);
        using var file = new MemoryStream();
        await Download.ToAsync(_web, new Uri(Site, $"{item.Info.Kind}s/packages/{item.Info.Name}{ExtensionPackage.Ending}"), file, item.Size, item.Sha256, stop: either.Token);
        file.Position = 0;
        return Accept(item, file);
    }

    /// <summary>
    /// The one place that every package from the site comes through, libraries too, once all of it is here and before
    /// anything is installed. An <see cref="InvalidDataException"/> refuses it, with the reason.
    /// </summary>
    private static ExtensionPackage Accept(CatalogItem item, Stream file)
    {
        var package = ExtensionPackage.Open(file);
        return package.Info.Name == item.Info.Name && package.Info.Kind == item.Info.Kind && package.Info.Version == item.Info.Version && package.Info.IsLibrary == item.Info.IsLibrary
            ? package.FromSite(item.Sha256) : throw new InvalidDataException($"the site has something else as {item.Info.Name}");
    }

    /// <summary>
    /// Notes which of those that are here are the site's, for the ones from before that was noted and for packages that
    /// came as files. Each is compared once with the package of its version.
    /// </summary>
    private async Task CompareAsync()
    {
        if (_isComparing)
        {
            return;
        }

        _isComparing = true;
        try
        {
            var found = false;
            foreach (var item in Items.Where(app.Extensions.CanCompare).ToList())
            {
                try
                {
                    found |= app.Extensions.Compare(await GetAsync(item, CancellationToken.None));
                }
                catch (Exception e) when (e is InvalidDataException or HttpRequestException { StatusCode: not null })
                {
                    // This one can't be had. The others may be.
                }
            }

            if (found)
            {
                Changed?.Invoke();
            }
        }
        catch (Exception e) when (Download.IsTrouble(e) || e is ObjectDisposedException)
        {
            // The next time will do.
        }
#pragma warning disable CA1031 // Nobody waits for this, so it has to be told here.
        catch (Exception e)
#pragma warning restore CA1031
        {
            app.Report(e);
        }
        finally
        {
            _isComparing = false;
        }
    }

    /// <summary>Now and then, asks for newer ones and tells of them once.</summary>
    internal void Tick()
    {
        if (_isChecking || !app.IsTimeToCheck(app.Settings.CatalogCheckedAt, app.Preferences.ExtensionCheck) || app.Clock.GetUtcNow() < _retryAt
            || !(app.Extensions.Available(isPlugin: false).Count + app.Extensions.Available(isPlugin: true).Count > 0))
        {
            return;
        }

        _isChecking = true;
        _ = CheckAsync();
    }

    private async Task CheckAsync()
    {
        try
        {
            if (await RefreshAsync() is { } problem)
            {
                // Nobody asked, so once isn't worth a word. An hour from now is soon enough.
                _retryAt = app.Clock.GetUtcNow() + TimeSpan.FromHours(1);
                if (!_ending.IsCancellationRequested)
                {
                    app.UpdateCheckFailed(app.Settings.CatalogTrouble, "scripts and plugins", problem[(problem.IndexOf(": ", StringComparison.Ordinal) + 2)..], "/script update");
                }

                return;
            }

            var (updates, own) = (Updates, UpdatesToAsk);
            var names = string.Join(", ", updates.Select(u => $"{u.Info.Name} {u.Info.Version}"));
            var all = names + "\n" + string.Join(", ", own.Select(u => $"{u.Info.Name} {u.Info.Version}"));
            if (all.Length > 1 && all != _told)
            {
                _told = all;
                var kinds = updates.Select(u => u.Info.Kind).Distinct().ToList();
                var yours = own.Count == 0 ? "" : app.Extensions.StayWords(own);
                app.Inform(names.Length == 0 ? yours : $"{Wording.Count(updates.Count, "script or plugin has an update", "scripts and plugins have updates")}: {names}. What's new: {string.Join(" and ", kinds.Select(k => $"/{k} news"))}. To install: {string.Join(" and ", kinds.Select(k => $"/{k} update"))}{(yours.Length > 0 ? ". " + yours : "")}");
            }
        }
#pragma warning disable CA1031 // Nobody waits for this, so it has to be told here.
        catch (Exception e)
#pragma warning restore CA1031
        {
            app.Report(e);
        }
        finally
        {
            _isChecking = false;
        }
    }

    /// <summary>Stops what is being got.</summary>
    public void Dispose()
    {
        _ending.Cancel();
        _ending.Dispose();
        _web?.Dispose();
    }
}
