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

/// <summary>
/// How a list of messages moves, the same in every program. It follows new messages while the user
/// is at the bottom, or nearly. Whoever reads further up is never moved.
/// </summary>
public static class ScrollRules
{
    /// <summary>This many rows from the bottom still count as there, since a wheel or a touchpad seldom stops exactly.</summary>
    public const double Slack = 2;

    /// <summary>Whether the list is at the bottom, with so many rows below what is on screen.</summary>
    public static bool IsAtEnd(double below) => below <= Slack;

    /// <summary>
    /// Whether new messages go on being followed after the user went to a line without the
    /// keyboard's focus going there. They do while the line is on the last screen: reading a few
    /// lines back isn't scrolling up.
    /// </summary>
    /// <param name="fromEnd">How many rows it is from the newest, which is 0.</param>
    /// <param name="visible">How many rows are on screen.</param>
    public static bool StillFollows(int fromEnd, double visible) => fromEnd == 0 || fromEnd < visible - 2;

    /// <summary>
    /// Whether a new message may move the list while it follows. With focus on a row, only as far
    /// as that row stays on screen, so that a screen reader or the keyboard never loses its place.
    /// </summary>
    public static bool MayMove(bool hasFocus, int fromEnd, double visible) => !hasFocus || fromEnd + 1 < visible - 2;

    /// <summary>Whether Jump to latest shows: a whole screen or more is below, and as many messages as the user wants.</summary>
    public static bool ShowsLatest(Preferences preferences, double below, double visible)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return preferences.JumpsToLatestAfter > 0 && below >= Math.Max(preferences.JumpsToLatestAfter, visible);
    }
}
