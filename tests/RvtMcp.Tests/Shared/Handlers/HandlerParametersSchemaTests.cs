using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests.Shared.Handlers;

/// <summary>
/// Every handler's <c>ParametersSchema</c> must be valid JSON. <c>SchemaValidator</c> fails open on a
/// schema it cannot parse, so a broken schema silently turns off the required-field and unknown-key
/// checks for that tool instead of failing a test.
/// </summary>
public class HandlerParametersSchemaTests
{
    [Fact]
    public void Every_literal_ParametersSchema_in_src_shared_parses_as_a_JSON_object()
    {
        var root = RepoRoot();
        var checkedCount = 0;
        var failures = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src", "shared"), "*.cs", SearchOption.AllDirectories))
        {
            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(path));
            foreach (var property in tree.GetRoot().DescendantNodes().OfType<PropertyDeclarationSyntax>()
                         .Where(p => p.Identifier.Text == "ParametersSchema"))
            {
                var expression = property.ExpressionBody?.Expression
                    ?? property.AccessorList?.Accessors
                        .FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration))?.ExpressionBody?.Expression;
                if (expression == null || !TryFold(expression, out var schema)) continue;
                checkedCount++;
                try { Assert.IsType<JObject>(JToken.Parse(schema)); }
                catch (Exception ex) { failures.Add(Path.GetRelativePath(root, path) + ": " + ex.Message); }
            }
        }

        Assert.True(checkedCount > 200, $"only {checkedCount} literal schemas were found; the scan no longer sees the handlers");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // A string literal, or literals joined with +. Anything else (constants, calls) is skipped.
    private static bool TryFold(ExpressionSyntax expression, out string value)
    {
        var parts = new StringBuilder();
        var ok = Fold(expression, parts);
        value = parts.ToString();
        return ok;
    }

    private static bool Fold(ExpressionSyntax expression, StringBuilder parts)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                parts.Append(literal.Token.ValueText);
                return true;
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                return Fold(binary.Left, parts) && Fold(binary.Right, parts);
            case ParenthesizedExpressionSyntax parenthesized:
                return Fold(parenthesized.Expression, parts);
            default:
                return false;
        }
    }

    private static string RepoRoot([CallerFilePath] string file = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(file)!);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "RvtMcp.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found from " + file);
    }
}
