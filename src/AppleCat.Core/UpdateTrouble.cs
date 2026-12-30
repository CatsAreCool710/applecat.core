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
/// How long looking for updates hasn't worked. Once is nothing to tell of, but somebody who gets no updates for
/// weeks should know. It is saved with the settings, one for each thing that is looked for.
/// </summary>
public sealed class UpdateTrouble
{
    /// <summary>So long it has to go on before the user hears of it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromDays(14);

    /// <summary>After such a break nobody can say that it didn't work meanwhile, as when AppleCat wasn't used.</summary>
    private static readonly TimeSpan Break = TimeSpan.FromDays(30);

    private const int FewestDays = 3;

    /// <summary>The first time since it worked last, or null when it works.</summary>
    public DateTimeOffset? Since { get; set; }

    /// <summary>The last time that counted.</summary>
    public DateTimeOffset Last { get; set; }

    /// <summary>On how many days it was tried.</summary>
    public int Days { get; set; }

    public bool IsTold { get; set; }

    /// <summary>It worked.</summary>
    public void Worked() => (Since, Last, Days, IsTold) = (null, default, 0, false);

    /// <summary>It didn't work, though AppleCat was connected. Returns since when, if the user should be told now.</summary>
    public DateTimeOffset? Failed(DateTimeOffset now)
    {
        if (Since is not { } since || now < Last || now - Last > Break)
        {
            // Once told, it is only told again after it has worked.
            (Since, Last, Days) = (now, now, 1);
            return null;
        }

        if (now - Last >= TimeSpan.FromDays(1))
        {
            (Last, Days) = (now, Days + 1);
        }

        if (IsTold || Days < FewestDays || now - since < Patience)
        {
            return null;
        }

        IsTold = true;
        return since;
    }
}

public sealed partial class ChatApp
{
    /// <summary>
    /// Notes that looking for updates didn't work when nobody had asked for it, and tells the user once when that goes on for
    /// weeks. One that was stopped isn't one that didn't work.
    /// </summary>
    /// <param name="what">What was looked for, such as "scripts and plugins".</param>
    /// <param name="why">The reason, without a full stop.</param>
    /// <param name="how">How the user tries it again, such as "/script update".</param>
    public void UpdateCheckFailed(UpdateTrouble trouble, string what, string why, string how)
    {
        ArgumentNullException.ThrowIfNull(trouble);
        if (!Networks.Any(n => n.IsConnected))
        {
            return;
        }

        if (trouble.Failed(Clock.GetUtcNow()) is { } since)
        {
            Inform($"Looking for updates of {what} hasn't worked since {Wording.Day(since)}: {why}. {how} tries it again");
        }

        SaveSoon();
    }
}
