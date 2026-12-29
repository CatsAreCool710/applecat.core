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
using System.Runtime.CompilerServices;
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

    /// <summary>What is wrong with a script whose parts go so far into each other that there is no room to read them.</summary>
    internal const string TooDeep = "It is nested too deeply to be read";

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

    /// <summary>Stands for a part of a text that only shows while the script runs.</summary>
    private const char Unknown = '\u0001';

    /// <summary>Whether a command line starts a program, also without showing it.</summary>
    public static bool RunsProgram(string? line) => UseOf(line) == Programs;

    /// <summary>What a command line uses, also within a command that runs others, such as /timer. Null for nothing of these.</summary>
    private static string? UseOf(string? line, int depth = 0)
    {
        if (line is null || line.TrimStart() is not { Length: > 0 } text || (text[0] != '/' && text[0] != Unknown && depth == 0))
        {
            // What has no slash is only said.
            return null;
        }

        var command = text.TrimStart('/', '^');
        var name = command.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var first, ..] ? first : "";
        if (name.Contains(Unknown, StringComparison.Ordinal))
        {
            return Hidden;
        }

        return name.Equals("exec", StringComparison.OrdinalIgnoreCase) ? Programs
            : depth < 5 && Commands.Inner(command) is { } inner ? Commands.SplitCommands(inner).Select(i => UseOf(i, depth + 1)).OfType<string>().OrderBy(u => u == Hidden).FirstOrDefault() : null;
    }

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
        catch (InsufficientExecutionStackException)
        {
            return new([], TooDeep);
        }
    }

    /// <summary>Finds the names that stand by themselves. In "a.files", files is only a part of a.</summary>
    private sealed class Finder : AstVisitor
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        /// <summary>Within a class, "this" is only ever one of its own things.</summary>
        private int _classes;

        protected override object? VisitClassBody(ClassBody node)
        {
            _classes++;
            var visited = base.VisitClassBody(node);
            _classes--;
            return visited;
        }

        protected override object? VisitThisExpression(ThisExpression node)
        {
            // By this, what stands by itself elsewhere can be reached under another name.
            if (_classes == 0)
            {
                Names.Add("globalThis");
            }

            return base.VisitThisExpression(node);
        }

        public override object? Visit(Node node)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return base.Visit(node);
        }

        /// <summary>A text as far as it is known. What isn't stands in it as <see cref="Unknown"/>.</summary>
        private static string Known(Node? node)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return node switch
            {
                StringLiteral text => text.Value,
                TemplateLiteral text => string.Concat(text.Quasis.Select((q, i) => (i > 0 ? Unknown.ToString() : "") + q.Value.Cooked)),
                BinaryExpression { Operator: Operator.Addition } sum => Known(sum.Left) + Known(sum.Right),
                _ => Unknown.ToString(),
            };
        }

        protected override object? VisitIdentifier(Identifier node)
        {
            // Under another name, nothing that is done with it can be seen.
            Names.Add(node.Name == "applecat" ? "eval" : node.Name);
            return base.VisitIdentifier(node);
        }

        /// <summary>A text that is all there, also one put together from pieces.</summary>
        private static string? TextOf(Node? node)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return node switch
            {
                StringLiteral text => text.Value,
                TemplateLiteral { Expressions.Count: 0 } text => text.Quasis[0].Value.Cooked,
                BinaryExpression { Operator: Operator.Addition } sum when TextOf(sum.Left) is { } left && TextOf(sum.Right) is { } right => left + right,
                _ => null,
            };
        }

        /// <summary>What a call calls, which is visited after it.</summary>
        private MemberExpression? _called;

        protected override object? VisitCallExpression(CallExpression node)
        {
            if (node.Callee is MemberExpression callee && (callee.Computed ? TextOf(callee.Property) : (callee.Property as Identifier)?.Name) is { } called)
            {
                _called = callee;
                var first = node.Arguments.Count > 0 ? node.Arguments[0] : null;
                if (called == "run" && first is not null and not (FunctionExpression or ArrowFunctionExpression) && UseOf(Known(first)) is { } use)
                {
                    Names.Add(use == Programs ? "programs" : "eval");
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
            else if (node.Object is not Identifier { Name: "applecat" })
            {
                Visit(node.Object);
            }

            if ((name == "run" && node != _called) || (name is null && node.Object is Identifier { Name: "applecat" }))
            {
                Names.Add("eval");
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
