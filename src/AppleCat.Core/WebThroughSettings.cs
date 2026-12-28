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

using System.Net;

namespace AppleCat.Core;

/// <summary>The proxy of AppleCat's settings as they are at the moment, and without one that of the system.</summary>
internal sealed class WebThroughSettings(ChatApp app) : IWebProxy
{
    public ICredentials? Credentials { get => Now.Credentials; set => throw new NotSupportedException(); }

    private IWebProxy Now => app.Proxy is { } proxy ? LinkPreviews.Through(proxy) : HttpClient.DefaultProxy;

    public Uri? GetProxy(Uri destination) => Now.GetProxy(destination);

    public bool IsBypassed(Uri host) => Now.IsBypassed(host);
}
