using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Acornima;
using Acornima.Ast;

namespace AppleCat.Core.Extensions;

/// <summary>
/// What can be said about a script before it runs: its first comment, and which things outside
/// AppleCat it names. It is for the user to know, and stops nothing.
/// </summary>
internal sealed partial record ScriptFacts(string About, ImmutableSortedSet<string> Uses, string? Problem)
{
    public const string Web = "the web";
    public const string Files = "files";
    public const string Programs = "other programs";
    public const string Secrets = "secrets of its own";

    private static readonly Dictionary<string, string> Outside = new(StringComparer.Ordinal)
    {
        ["fetch"] = Web,
        ["files"] = Files,
        ["programs"] = Programs,
        ["secrets"] = Secrets,
    };

    public static ScriptFacts Of(string source)
    {
        var about = FirstComment().Match(source) is { Success: true } comment ? comment.Groups["text"].Value.Trim() : "";
        try
        {
            var finder = new Finder();
            finder.Visit(new Parser().ParseScript(source));
            return new(about, [.. finder.Names.Select(n => Outside.GetValueOrDefault(n)).OfType<string>()], null);
        }
        catch (ParseErrorException e)
        {
            return new(about, [], $"{e.Description} in line {e.LineNumber}");
        }
    }

    [GeneratedRegex(@"\A\s*(?://+|/\*+)[ \t]*(?<text>[^\r\n]*?)[ \t]*(?:\*/|[\r\n]|\z)")]
    private static partial Regex FirstComment();

    /// <summary>Finds the names that stand by themselves. In "a.files", files is only a part of a.</summary>
    private sealed class Finder : AstVisitor
    {
        public HashSet<string> Names { get; } = new(StringComparer.Ordinal);

        protected override object? VisitIdentifier(Identifier node)
        {
            Names.Add(node.Name);
            return base.VisitIdentifier(node);
        }

        protected override object? VisitMemberExpression(MemberExpression node)
        {
            if (node.Computed || node.Object is Identifier { Name: "globalThis" })
            {
                return base.VisitMemberExpression(node);
            }

            Visit(node.Object);
            return node;
        }
    }
}
