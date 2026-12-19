using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// DF0135: <c>TableEntity.TestField</c> takes the field name from the expression of its first argument. A name passed
/// by hand (<c>TestField(Code, nameof(Code))</c>) would be read as the expected value on a text field and compare the
/// field against its own name.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestFieldAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor FieldNamePassed = new(
        "DF0135", "TestField with the field name as an argument", "TestField takes the field name from its first argument; pass only the field ('TestField({0})') or the field and the value it must have", "DotFoundry", DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "TestField(Field) fails if the field holds its type's default value and TestField(Field, value) fails if it holds another value; the name shown in the error is taken from the expression.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(FieldNamePassed);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var entity = start.Compilation.GetTypeByMetadataName("DotFoundry.Tables.TableEntity");
            if (entity is null) return;
            start.RegisterOperationAction(operation => Analyze(operation, entity), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol entity)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (method.Name != "TestField" || !SymbolEqualityComparer.Default.Equals(method.ContainingType, entity)) return;
        foreach (var argument in invocation.Arguments)
        {
            var namePassed = argument.ArgumentKind == ArgumentKind.Explicit && argument.Parameter?.Name == "field";
            if (!namePassed && Unwrap(argument.Value) is not INameOfOperation) continue;
            var field = invocation.Arguments.Length > 0 ? invocation.Arguments[0].Value.Syntax.ToString() : "Field";
            context.ReportDiagnostic(Diagnostic.Create(FieldNamePassed, argument.Syntax.GetLocation(), field));
            return;
        }
    }

    private static IOperation Unwrap(IOperation operation)
    {
        while (operation is IConversionOperation conversion) operation = conversion.Operand;
        return operation;
    }
}
