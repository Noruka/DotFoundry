using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// DF0092 (punto 17, 15/10/2026): un error que ve el usuario (una excepción que hereda de <c>PlatformException</c>, como
/// <c>FieldValidationException</c>) con el mensaje escrito tal cual, un literal o una cadena interpolada, no se puede
/// traducir. El mensaje va por <c>T("The account {0} is blocked.", No)</c> (<c>using static DotFoundry.Globalization.Translations;</c>),
/// que lo busca en <c>Translations/{ensamblado}.{idioma}.json</c> y pone los argumentos con el formato del usuario.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UntranslatedMessageAnalyzer : DiagnosticAnalyzer
{
    public const string PlatformExceptionName = "DotFoundry.Tables.PlatformException";

    public static readonly DiagnosticDescriptor UntranslatedMessage = new(
        "DF0092", "Message without translation", "The message of {0} is written as is and cannot be translated; pass it through T(\"…\", arguments)", "DotFoundry", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        description: "Messages shown to users go through Translations.T, with the English text as the key and {0} placeholders for the values, so the user sees them in their language.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(UntranslatedMessage);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var platformException = start.Compilation.GetTypeByMetadataName(PlatformExceptionName);
            if (platformException is null) return;
            start.RegisterOperationAction(operation => Analyze(operation, platformException), OperationKind.ObjectCreation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol platformException)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (creation.Type is not INamedTypeSymbol type || !Inherits(type, platformException)) return;
        foreach (var argument in creation.Arguments)
        {
            if (argument.Parameter is not { Name: "message" } || argument.Parameter.Type.SpecialType != SpecialType.System_String) continue;
            if (IsWritten(argument.Value))
                context.ReportDiagnostic(Diagnostic.Create(UntranslatedMessage, argument.Syntax.GetLocation(), type.Name));
        }
    }

    /// <summary>Un texto escrito tal cual: literal, interpolado o concatenado (no un valor que viene de otra parte, como <c>T(…)</c>).</summary>
    private static bool IsWritten(IOperation value)
    {
        while (value is IConversionOperation conversion) value = conversion.Operand;
        return value switch
        {
            ILiteralOperation { ConstantValue: { HasValue: true, Value: string text } } => text.Length > 0,
            IInterpolatedStringOperation => true,
            IBinaryOperation { OperatorKind: BinaryOperatorKind.Add } binary => IsWritten(binary.LeftOperand) || IsWritten(binary.RightOperand),
            IConditionalOperation conditional => IsWritten(conditional.WhenTrue) || conditional.WhenFalse is { } otherwise && IsWritten(otherwise),
            ICoalesceOperation coalesce => IsWritten(coalesce.WhenNull),
            _ => false,
        };
    }

    private static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
        return false;
    }
}
