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

namespace AppleCat.Core.Extensions;

/// <summary>
/// What goes into the error log about a mistake of a script or plugin. Its own words stay out: they can
/// have what people said in them. The user sees those in AppleCat.
/// </summary>
internal sealed class ExtensionMistake : Exception
{
    private readonly string _text;

    internal ExtensionMistake(Extension extension, Exception mistake)
    {
        var inner = mistake is System.Reflection.TargetInvocationException { InnerException: { } cause } ? cause : mistake;
        var line = ScriptRunner.LineOf(inner);
        _text = $"{(extension.IsPlugin ? "Plugin" : "Script")} {extension.Name}: {inner.GetType().Name}{(line > 0 ? $" in line {line}" : "")}"
            + (extension.IsPlugin ? Environment.NewLine + inner.StackTrace : "");
    }

    /// <inheritdoc/>
    public override string Message => _text;

    /// <inheritdoc/>
    public override string ToString() => _text;
}
