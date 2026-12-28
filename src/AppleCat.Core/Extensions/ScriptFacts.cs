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

    /// <summary>Whether a command line starts a program, also without showing it.</summary>
    public static bool RunsProgram(string? line) =>
        line?.TrimStart().TrimStart('/', '^').Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var name, ..] && name.Equals("exec", StringComparison.OrdinalIgnoreCase);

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

        /// <summary>A text that is all there, also one put together from pieces.</summary>
        private static string? TextOf(Node? node) => node switch
        {
            StringLiteral text => text.Value,
            TemplateLiteral { Expressions.Count: 0 } text => text.Quasis[0].Value.Cooked,
            BinaryExpression { Operator: Operator.Addition } sum when TextOf(sum.Left) is { } left && TextOf(sum.Right) is { } right => left + right,
            _ => null,
        };

        protected override object? VisitCallExpression(CallExpression node)
        {
            if (node.Callee is MemberExpression { Computed: false, Property: Identifier { Name: var called } })
            {
                var first = node.Arguments.Count > 0 ? node.Arguments[0] : null;
                if (called == "run" && RunsProgram(first is TemplateLiteral text ? text.Quasis[0].Value.Cooked : first is BinaryExpression sum ? TextOf(sum) ?? TextOf(sum.Left) : TextOf(first)))
                {
                    Names.Add("programs");
                }

                // A picture can come from the web or from a file.
                if (called == "picture" && node.Callee is MemberExpression { Object: Identifier { Name: "applecat" } })
                {
                    NotePicture(TextOf(first) ?? (first as TemplateLiteral)?.Quasis[0].Value.Cooked);
                }
            }

            return base.VisitCallExpression(node);
        }

        private void NotePicture(string? source)
        {
            if (source?.StartsWith("data:", StringComparison.OrdinalIgnoreCase) != true)
            {
                Names.Add(source is null || source.Contains("://", StringComparison.Ordinal) ? "fetch" : "files");
            }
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
            var name = node.Computed ? TextOf(node.Property) : (node.Property as Identifier)?.Name;
            if (node.Object is Identifier { Name: "globalThis" } or ThisExpression)
            {
                // By these, what stands by itself elsewhere can be reached too.
                Names.Add(name ?? "globalThis");
            }
            else
            {
                Visit(node.Object);
            }

            if (node.Object is Identifier { Name: "applecat" } && name is "key" or "browse")
            {
                Names.Add(name == "key" ? "secrets" : "fetch");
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
