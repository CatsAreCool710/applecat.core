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

using AppleCat.Core.Extensions;
using AppleCat.Irc.Session;

namespace AppleCat.TestPlugin;

public sealed class TestPlugin : IPlugin
{
    public void Start(Extension applecat)
    {
        ArgumentNullException.ThrowIfNull(applecat);
        applecat.OnEvent<MessageEvent>((_, message) => message with { Text = message.Text + ", says a plugin" });
        var asked = 0;
        applecat.VariableSpace = "test";
        applecat.AddVariable("asked", "how often this was asked for", () => $"{++asked}");
        applecat.AddVariable("broken", "", () => throw new InvalidOperationException());
        applecat.AddCommand("plugged", "", "Says that it is there", call =>
        {
            call.App.Announcer.Answer("plugged in");
            return Task.FromResult(true);
        });
    }
}
