using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RPM.Analyzers;

/// <summary>
/// RPM021: a number read from a <c>JsonElement</c> outside <c>JsonNumber</c>.
///
/// <para><c>JsonElement.TryGetInt32</c> and the other <c>TryGet</c> methods for numbers throw for a value
/// that is not a number, such as <c>null</c>. They do not return false. The <c>Get</c> methods throw
/// too. <c>JsonNumber</c> checks the kind of the value first and returns null.</para>
///
/// <para>Matched on the declaring type rather than on a file name, so moving code to another file does
/// not change what is allowed.</para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class JsonNumberAnalyzer : DiagnosticAnalyzer
{
    private const string Allowed = "JsonNumber";

    private static readonly ImmutableHashSet<string> NumberReads = ImmutableHashSet.Create(
        "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "Decimal");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Rules.JsonNumber);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(Inspect, OperationKind.Invocation);
    }

    private static void Inspect(OperationAnalysisContext context)
    {
        var call = (IInvocationOperation)context.Operation;
        var method = call.TargetMethod;
        if (method.ContainingType is not { Name: "JsonElement" } type
            || type.ContainingNamespace?.ToDisplayString() != "System.Text.Json")
            return;

        var name = method.Name;
        var number = name.StartsWith("TryGet", System.StringComparison.Ordinal) ? name.Substring(6)
                   : name.StartsWith("Get", System.StringComparison.Ordinal) ? name.Substring(3)
                   : null;
        if (number is null || !NumberReads.Contains(number))
            return;

        for (var owner = context.ContainingSymbol.ContainingType; owner is not null; owner = owner.ContainingType)
            if (owner.Name == Allowed)
                return;

        context.ReportDiagnostic(Diagnostic.Create(Rules.JsonNumber, call.Syntax.GetLocation(), name));
    }
}
