using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RPM.Analyzers;

/// <summary>
/// RPM020: a library row's file found without <c>LibraryFiles</c>.
///
/// <para>Two shapes are refused outside <c>LibraryFiles</c>:</para>
/// <list type="bullet">
/// <item><c>Path.Combine</c> with an argument that reads a row's key: a member named <c>RelativePath</c>, or a
/// local or parameter named <c>relative...</c> or <c>rel</c> (also through <c>.Replace(...)</c>). That joins
/// a folder and a key, which is not the file of an outside row.</item>
/// <item><c>Path.GetRelativePath</c> whose first argument names a root (an identifier or member whose
/// name contains "root"). That makes a key from a path, which gives "../.." for an outside file.</item>
/// </list>
///
/// <para>The second shape is matched on the name, because a root is a plain string. A folder that is not
/// the library folder (a source folder, a staging folder) is named for what it is and is not
/// matched.</para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LibraryPathAnalyzer : DiagnosticAnalyzer
{
    private const string Allowed = "LibraryFiles";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Rules.LibraryPath);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Inspect, SyntaxKind.InvocationExpression);
    }

    private static void Inspect(SyntaxNodeAnalysisContext context)
    {
        var call = (InvocationExpressionSyntax)context.Node;
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null,
        };
        if (name is not ("Combine" or "GetRelativePath"))
            return;

        if (context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol
            is not IMethodSymbol { ContainingType: { Name: "Path" } type } method
            || type.ContainingNamespace?.ToDisplayString() != "System.IO")
            return;

        if (DeclaredInAllowedType(call))
            return;

        if (method.Name == "Combine")
        {
            foreach (var argument in call.ArgumentList.Arguments)
            {
                if (!ReadsRelativePath(argument.Expression))
                    continue;
                context.ReportDiagnostic(Diagnostic.Create(Rules.LibraryPath, call.GetLocation(),
                    "Path.Combine joins a folder and a row's key"));
                return;
            }
            return;
        }

        if (call.ArgumentList.Arguments.Count > 0 && NamesARoot(call.ArgumentList.Arguments[0].Expression))
            context.ReportDiagnostic(Diagnostic.Create(Rules.LibraryPath, call.GetLocation(),
                "Path.GetRelativePath makes a key from a path relative to a root"));
    }

    /// <summary>The expression is <c>x.RelativePath</c>, possibly followed by calls such as
    /// <c>.Replace('/', ...)</c>.</summary>
    private static bool ReadsRelativePath(ExpressionSyntax expression)
    {
        for (var walk = expression; ;)
        {
            switch (walk)
            {
                case MemberAccessExpressionSyntax member when IsKeyName(member.Name.Identifier.ValueText):
                    return true;
                case IdentifierNameSyntax identifier when IsKeyName(identifier.Identifier.ValueText):
                    return true;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner }:
                    walk = inner.Expression;
                    continue;
                case ParenthesizedExpressionSyntax parenthesized:
                    walk = parenthesized.Expression;
                    continue;
                default:
                    return false;
            }
        }
    }

    /// <summary>A member or variable that holds a row's key: <c>RelativePath</c> itself, or a local or
    /// parameter named for it (<c>relative</c>, <c>relativePath</c>, <c>rel</c>). Helpers that take a key
    /// and join it to the folder are found this way.</summary>
    private static bool IsKeyName(string name) =>
        name == "rel" || name.IndexOf("relative", StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool NamesARoot(ExpressionSyntax expression)
    {
        var name = expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => null,
        };
        return name is not null && name.IndexOf("root", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool DeclaredInAllowedType(SyntaxNode node)
    {
        for (var walk = node.Parent; walk is not null; walk = walk.Parent)
            if (walk is TypeDeclarationSyntax declared && declared.Identifier.ValueText == Allowed)
                return true;

        return false;
    }
}
