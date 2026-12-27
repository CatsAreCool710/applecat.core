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

/// <summary>A part of a <see cref="ScreenContent"/>: some text and buttons, under a heading if it has one.</summary>
/// <param name="Key">Parts with the same key are the same one, changed.</param>
/// <param name="Heading">What it is about, or empty.</param>
/// <param name="Text">Plain text, of any number of lines.</param>
public sealed record ScreenPart(string Key, string Heading, string Text)
{
    public IReadOnlyList<ScreenButton> Buttons { get; init; } = [];

    /// <summary>What it says is spoken when it changes, such as the score of a game.</summary>
    public bool IsLive { get; init; }

    /// <summary>All of it as one text.</summary>
    public string Whole => string.Join("\n", new[] { Heading, Text }.Where(t => t.Length > 0));
}

/// <summary>A button of a <see cref="ScreenPart"/>.</summary>
/// <param name="Title">What it is called, with an underscore before its letter if it has one.</param>
public sealed record ScreenButton(string Title, Action Run)
{
    public bool IsEnabled { get; init; } = true;
}

/// <summary>
/// A window with texts and buttons that can change while it is open, as a plugin or a script
/// describes it: a game, a dashboard, a small tool. It is used from the thread of the interface only.
/// </summary>
public sealed class ScreenContent(string title)
{
    public string Title => title;

    public IReadOnlyList<ScreenPart> Parts { get; private set; } = [];

    /// <summary>It is on screen.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The parts are others now.</summary>
    public event Action? Changed;

    /// <summary>Asks the program to close it.</summary>
    public event Action? Closing;

    /// <summary>It was closed, by whoever.</summary>
    public event Action? Closed;

    /// <summary>Speaks a live part.</summary>
    internal Action<string>? Speaker { get; set; }

    internal Action<Action>? Runner { get; set; }

    /// <summary>Shows these parts from now on. The user stays where they are when that is still there.</summary>
    public void Set(IEnumerable<ScreenPart> parts)
    {
        var before = Parts.ToDictionary(p => p.Key);
        Parts = [.. parts.DistinctBy(p => p.Key)];
        Changed?.Invoke();
        if (IsOpen)
        {
            foreach (var part in Parts.Where(p => p.IsLive && p.Text.Length > 0 && before.GetValueOrDefault(p.Key)?.Text != p.Text))
            {
                Speaker?.Invoke(part.Text);
            }
        }
    }

    /// <summary>Uses a button.</summary>
    public void Use(ScreenButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!button.IsEnabled)
        {
            return;
        }

        if (Runner is { } run)
        {
            run(button.Run);
        }
        else
        {
            button.Run();
        }
    }

    public void Close() => Closing?.Invoke();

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
}
