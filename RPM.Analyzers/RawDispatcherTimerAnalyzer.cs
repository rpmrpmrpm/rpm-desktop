using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RPM.Analyzers;

/// <summary>
/// RPM019: <c>DispatcherQueue.CreateTimer</c> called anywhere but <c>UiTimer</c>.
///
/// <para>On the WinUI head an exception that leaves a timer's Tick handler ends the process inside
/// CoreMessagingXP, before any managed handler runs, so the crash report holds only an error code.
/// UiTimer records the exception first. A timer made here directly would skip that.</para>
///
/// <para>Matched on the declaring type rather than on a file name, so moving code to another file does
/// not change what is allowed.</para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RawDispatcherTimerAnalyzer : DiagnosticAnalyzer
{
    private const string Allowed = "UiTimer";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Rules.RawDispatcherTimer);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Inspect, SyntaxKind.InvocationExpression);
    }

    private static void Inspect(SyntaxNodeAnalysisContext context)
    {
        var call = (InvocationExpressionSyntax)context.Node;

        if (context.SemanticModel.GetSymbolInfo(call, context.CancellationToken).Symbol
            is not IMethodSymbol { Name: "CreateTimer" } method)
            return;

        if (method.ContainingType?.Name != "DispatcherQueue")
            return;

        if (DeclaredInAllowedType(call))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Rules.RawDispatcherTimer, call.GetLocation()));
    }

    private static bool DeclaredInAllowedType(SyntaxNode node)
    {
        for (var walk = node.Parent; walk is not null; walk = walk.Parent)
            if (walk is TypeDeclarationSyntax declared && declared.Identifier.ValueText == Allowed)
                return true;

        return false;
    }
}
