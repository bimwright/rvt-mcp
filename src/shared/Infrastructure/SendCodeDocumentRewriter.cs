using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RvtMcp.Plugin
{
    // Bind real Revit methods, never text-match arbitrary .Close calls or string literals.
    internal sealed class SendCodeDocumentRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _model;
        private SendCodeDocumentRewriter(SemanticModel model) { _model = model; }

        internal static CSharpCompilation Apply(CSharpCompilation compilation, SyntaxTree tree)
        {
            var root = new SendCodeDocumentRewriter(compilation.GetSemanticModel(tree)).Visit(tree.GetRoot());
            return compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(root, tree.Options));
        }

        public override SyntaxNode VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
        {
            // Conditional member bindings cannot be detached from their receiver. Leave that
            // arm intact; callers can explicitly TrackOpened around the whole expression.
            return node.WithExpression((ExpressionSyntax)Visit(node.Expression));
        }

        public override SyntaxNode VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
        {
            var ctor = _model.GetSymbolInfo(node).Symbol as IMethodSymbol;
            var visited = (ObjectCreationExpressionSyntax)base.VisitObjectCreationExpression(node);
            if (ctor != null && IsTrackedMutationScopeType(ctor.ContainingType) && visited.ArgumentList != null)
                return visited.WithArgumentList(WrapDocumentArgument(ctor, visited.ArgumentList));
            return visited;
        }

        public override SyntaxNode VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node)
        {
            var ctor = _model.GetSymbolInfo(node).Symbol as IMethodSymbol;
            var visited = (ImplicitObjectCreationExpressionSyntax)base.VisitImplicitObjectCreationExpression(node);
            if (ctor != null && IsTrackedMutationScopeType(ctor.ContainingType) && visited.ArgumentList != null)
                return visited.WithArgumentList(WrapDocumentArgument(ctor, visited.ArgumentList));
            return visited;
        }

        public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var method = _model.GetSymbolInfo(node).Symbol as IMethodSymbol;
            var visited = (InvocationExpressionSyntax)base.VisitInvocationExpression(node);
            var owner = method?.ContainingType.ToDisplayString();
            if (owner == "Autodesk.Revit.DB.Document" && method.Name == "Close"
                && method.Parameters.Length == 1 && method.Parameters[0].Type.SpecialType == SpecialType.System_Boolean
                && visited.Expression is MemberAccessExpressionSyntax member)
            {
                var arguments = visited.ArgumentList.Arguments.Insert(0, SyntaxFactory.Argument(member.Expression));
                return SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression("global::RvtMcp.Plugin.McpDocument.Close"),
                    SyntaxFactory.ArgumentList(arguments)).WithTriviaFrom(node);
            }
            if (owner == "Autodesk.Revit.DB.Document"
                && (method.Name == "LoadFamily" || method.Name == "LoadFamilySymbol"))
            {
                if (HasDocumentParameter(method))
                    return visited.WithArgumentList(WrapDocumentArgument(method, visited.ArgumentList));
                if (visited.Expression is MemberAccessExpressionSyntax loadMember
                    && !(loadMember.Expression is BaseExpressionSyntax))
                    return visited.WithExpression(loadMember.WithExpression(WrapPrepareForMutation(loadMember.Expression)));
            }
            if (method?.ReturnType.ToDisplayString() == "Autodesk.Revit.DB.Document"
                && ((owner == "Autodesk.Revit.ApplicationServices.Application"
                    && (method.Name == "OpenDocumentFile" || method.Name == "NewFamilyDocument" || method.Name == "NewProjectDocument"))
                    || (owner == "Autodesk.Revit.DB.Document" && method.Name == "EditFamily")))
                return SyntaxFactory.InvocationExpression(SyntaxFactory.ParseExpression("global::RvtMcp.Plugin.McpDocument.TrackOpened"),
                    SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(SyntaxFactory.Argument(visited.WithoutTrivia()))))
                    .WithTriviaFrom(node);
            return visited;
        }

        private static bool IsTrackedMutationScopeType(INamedTypeSymbol type)
        {
            if (type == null) return false;
            var name = type.ToDisplayString();
            if (name == "Autodesk.Revit.DB.Transaction"
                || name == "Autodesk.Revit.DB.TransactionGroup"
                || name == "Autodesk.Revit.DB.StairsEditScope"
                || name == "Autodesk.Revit.DB.SketchEditScope")
                return true;
            for (var baseType = type.BaseType; baseType != null; baseType = baseType.BaseType)
                if (baseType.ToDisplayString() == "Autodesk.Revit.DB.EditScope") return true;
            return false;
        }

        private static bool HasDocumentParameter(IMethodSymbol method)
        {
            for (int i = 0; i < method.Parameters.Length; i++)
                if (method.Parameters[i].Type.ToDisplayString() == "Autodesk.Revit.DB.Document"
                    && method.Parameters[i].RefKind == RefKind.None)
                    return true;
            return false;
        }

        private static ArgumentListSyntax WrapDocumentArgument(IMethodSymbol method, ArgumentListSyntax arguments)
        {
            if (method == null || arguments == null || arguments.Arguments.Count == 0) return arguments;
            int paramIndex = -1;
            for (int i = 0; i < method.Parameters.Length; i++)
            {
                if (method.Parameters[i].Type.ToDisplayString() == "Autodesk.Revit.DB.Document"
                    && method.Parameters[i].RefKind == RefKind.None)
                {
                    paramIndex = i;
                    break;
                }
            }
            if (paramIndex < 0) return arguments;
            var paramName = method.Parameters[paramIndex].Name;
            int argIndex = -1;
            for (int i = 0; i < arguments.Arguments.Count; i++)
            {
                var arg = arguments.Arguments[i];
                if (arg.NameColon != null)
                {
                    if (arg.NameColon.Name.Identifier.ValueText == paramName) { argIndex = i; break; }
                }
                else if (i == paramIndex)
                {
                    argIndex = i;
                    break;
                }
            }
            if (argIndex < 0) return arguments;
            var target = arguments.Arguments[argIndex];
            var wrapped = target.WithExpression(WrapPrepareForMutation(target.Expression));
            return arguments.WithArguments(arguments.Arguments.Replace(target, wrapped));
        }

        private static InvocationExpressionSyntax WrapPrepareForMutation(ExpressionSyntax expr)
        {
            return SyntaxFactory.InvocationExpression(
                SyntaxFactory.ParseExpression("global::RvtMcp.Plugin.McpDocument.PrepareForMutation"),
                SyntaxFactory.ArgumentList(SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Argument(expr.WithoutTrivia()))))
                .WithTriviaFrom(expr);
        }
    }
}
