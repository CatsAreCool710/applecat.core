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
using Acornima;
using Acornima.Ast;

namespace AppleCat.Core.Extensions;

/// <summary>
/// What can be said about a script before it runs: which things outside AppleCat it names. It is for the user to know, and stops nothing.
/// </summary>
internal sealed record ScriptFacts(ImmutableSortedSet<string> Uses, string? Problem)
{
    public const string Web = "the web";
    public const string Files = "files";
    public const string Programs = "other programs";
    public const string Secrets = "secrets of its own";

    /// <summary>It makes code or names while it runs, so what it uses can't be seen before.</summary>
    public const string Hidden = "things that can't be told beforehand";

    private static readonly Dictionary<string, string> Outside = new(StringComparer.Ordinal)
    {
        ["fetch"] = Web,
        ["files"] = Files,
        ["programs"] = Programs,
        ["secrets"] = Secrets,
        ["eval"] = Hidden,
        ["Function"] = Hidden,
        ["constructor"] = Hidden,
        ["globalThis"] = Hidden,
    };

    public static ScriptFacts Of(string source)
    {
        try
        {
            var finder = new Finder();
            finder.Visit(new Parser().ParseScript(source));
            return new([.. finder.Names.Select(n => Outside.GetValueOrDefault(n)).OfType<string>()], null);
        }
        catch (ParseErrorException e)
        {
            return new([], $"{e.Description} in line {e.LineNumber}");
        }
    }

    /// <summary>Finds the names that stand by themselves. In "a.files", files is only a part of a.</summary>
    private sealed class Finder : AstVisitor
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        protected override object? VisitIdentifier(Identifier node)
        {
            Names.Add(node.Name);
            return base.VisitIdentifier(node);
        }

        protected override object? VisitObjectProperty(ObjectProperty node)
        {
            // What something is called within an object isn't the thing itself.
            if (node.Computed)
            {
                Visit(node.Key);
            }

            Visit(node.Value);
            return node;
        }

        protected override object? VisitMemberExpression(MemberExpression node)
        {
            var name = node.Computed ? (node.Property as StringLiteral)?.Value : (node.Property as Identifier)?.Name;
            if (node.Object is Identifier { Name: "globalThis" } or ThisExpression)
            {
                // By these, what stands by itself elsewhere can be reached too.
                Names.Add(name ?? "globalThis");
            }
            else
            {
                Visit(node.Object);
            }

            if (name == "key" && node.Object is Identifier { Name: "applecat" })
            {
                Names.Add("secrets");
            }

            if (name is "pickFile" or "pickFolder" or "transfers" or "constructor")
            {
                Names.Add(name == "constructor" ? name : "files");
            }

            if (node.Computed)
            {
                Visit(node.Property);
            }

            return node;
        }
    }
}
