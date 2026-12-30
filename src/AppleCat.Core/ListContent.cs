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

namespace AppleCat.Core;

/// <summary>One row of a <see cref="ListContent"/>. Rows with the same key are the same one, changed.</summary>
/// <param name="Text">All of the row, as it is shown and read.</param>
public sealed record ListEntry(string Key, string Text)
{
    /// <summary>What a script or plugin wants to find again, such as what the row stands for.</summary>
    public object? Tag { get; init; }

    public override string ToString() => Text;
}

/// <summary>Something to do with the chosen rows, as a button and in their menu.</summary>
/// <param name="Title">What it is called, with an underscore before its letter if it has one.</param>
/// <param name="Run">Does it, with the rows that are chosen.</param>
public sealed record ListCommand(string Title, Action<IReadOnlyList<ListEntry>> Run)
{
    /// <summary>It needs a row. One without is for the whole list, such as Clear.</summary>
    public bool NeedsRow { get; init; } = true;

    /// <summary>The window closes when it is used.</summary>
    public bool Closes { get; init; }

    /// <summary>Whether it can be used for a row just now. Null for always.</summary>
    public Func<ListEntry, bool>? IsFor { get; init; }
}

/// <summary>
/// A window with a list, as the core, a plugin or a script describes it. Each program shows it in
/// its own way. It is used from the thread of the interface only.
/// </summary>
/// <param name="title">The title of the window, and the name of the list.</param>
public sealed class ListContent(string title)
{
    public string Title => title;

    /// <summary>A sentence or two above the list, or empty.</summary>
    public string About { get => _about; init => _about = value; }

    private string _about = "";

    /// <summary>
    /// Changes <see cref="About"/> while the list is open. It isn't a setter, as plugins that were built
    /// before there was one wouldn't find what they set now.
    /// </summary>
    public void Explain(string about)
    {
        ArgumentNullException.ThrowIfNull(about);
        if (_about != about)
        {
            _about = about;
            Changed?.Invoke();
        }
    }

    /// <summary>What to say when there are no rows.</summary>
    public string Empty { get; init; } = "Nothing here";

    /// <summary>The first one that needs a row is for Enter too.</summary>
    public IReadOnlyList<ListCommand> Buttons { get; init; } = [];

    /// <summary>There is a box to type in that leaves only the rows with those words.</summary>
    public bool HasFilter { get; init; }

    /// <summary>Several rows can be chosen at once.</summary>
    public bool TakesSeveral { get; init; }

    public IReadOnlyList<ListEntry> Rows { get; private set; } = [];

    /// <summary>It is on screen.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The rows or the text above them changed.</summary>
    public event Action? Changed;

    /// <summary>Asks the program to close it.</summary>
    public event Action? Closing;

    /// <summary>It was closed, by whoever.</summary>
    public event Action? Closed;

    /// <summary>Shows these rows from now on. The user stays on the row they are at.</summary>
    public void Set(IEnumerable<ListEntry> rows)
    {
        Rows = [.. rows.DistinctBy(r => r.Key)];
        Changed?.Invoke();
    }

    public void Close() => Closing?.Invoke();

    internal Action<ListCommand, IReadOnlyList<ListEntry>>? Runner { get; set; }

    /// <summary>Uses a button for some rows. Those that it isn't for are left out.</summary>
    public void Use(ListCommand button, IReadOnlyList<ListEntry> rows)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (button.NeedsRow)
        {
            rows = [.. rows.Where(r => CanUse(button, r))];
            if (rows.Count == 0)
            {
                return;
            }
        }

        if (Runner is { } run)
        {
            run(button, rows);
        }
        else
        {
            button.Run(rows);
        }

        if (button.Closes)
        {
            Close();
        }
    }

    /// <summary>Whether a button is for this row.</summary>
    public static bool CanUse(ListCommand button, ListEntry row)
    {
        ArgumentNullException.ThrowIfNull(button);
        return button.IsFor?.Invoke(row) != false;
    }

    /// <summary>For the program that shows it.</summary>
    public void Opened() => IsOpen = true;

    /// <summary>For the program that showed it.</summary>
    public void WasClosed()
    {
        if (IsOpen)
        {
            IsOpen = false;
            Closed?.Invoke();
        }
    }

    /// <summary>The rows that have all the words of a text.</summary>
    public IReadOnlyList<ListEntry> Matching(string words)
    {
        var all = CommandCall.Words(words);
        return all.Length == 0 ? Rows : [.. Rows.Where(r => Array.TrueForAll(all, w => r.Text.Contains(w, StringComparison.CurrentCultureIgnoreCase)))];
    }
}

/// <summary>Something to ask the user, in a window with fields.</summary>
/// <param name="Title">The title of the window.</param>
/// <param name="Text">What it is about, or empty.</param>
/// <param name="Fields">What to fill in. Without any it is a question to say yes to.</param>
public sealed record Question(string Title, string Text, IReadOnlyList<Extensions.ExtensionSetting> Fields)
{
    /// <summary>The button that says yes.</summary>
    public string Yes { get; init; } = "OK";

    /// <summary>What is wrong with a field's value, or null.</summary>
    public static string? WhyNot(Extensions.ExtensionSetting field, string value)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Take(value).Problem is { } problem ? $"{field.Label}: {problem}" : null;
    }
}
