using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// Transactions: DF0192 warns about <c>IDataContext.CommitAsync</c> inside a table hook (<c>OnInsertAsync</c>…), a
/// <c>Validations</c> method or a table event subscriber, where the platform refuses it at run time; DF0193 warns about <c>ForUpdate()</c> followed by an
/// aggregate (<c>Count</c>, <c>Sum</c>, <c>Any</c>, <c>GroupBy</c>, <c>Distinct</c>…), which PostgreSQL does not lock.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TransactionAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor CommitInsideSave = new(
        "DF0192", "CommitAsync while records are being saved", "CommitAsync in {0} is refused when it runs: records are being saved and the save cannot be split", "DotFoundry", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        description: "Table hooks (OnInsert, OnModify, OnDelete), field rules and change reactions (Validations) and table event subscribers run inside a save or a field validation; commit from the action, job or integration subscriber that started it.");

    public static readonly DiagnosticDescriptor ForUpdateOnAggregate = new(
        "DF0193", "ForUpdate on an aggregate", "ForUpdate() followed by {0} cannot lock rows; read the rows with ForUpdate and count or add them up afterwards", "DotFoundry", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        description: "PostgreSQL does not allow FOR UPDATE with aggregates, GROUP BY or DISTINCT.");

    private static readonly ImmutableHashSet<string> Hooks = ImmutableHashSet.Create(
        "OnInsert", "OnModify", "OnDelete", "OnInsertAsync", "OnModifyAsync", "OnDeleteAsync");

    private static readonly ImmutableHashSet<string> Aggregates = ImmutableHashSet.Create(
        "Count", "LongCount", "Sum", "Average", "Min", "Max", "Any", "All", "Contains", "GroupBy", "Distinct", "Aggregate",
        "CountAsync", "LongCountAsync", "SumAsync", "AverageAsync", "MinAsync", "MaxAsync", "AnyAsync", "AllAsync", "ContainsAsync");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(CommitInsideSave, ForUpdateOnAggregate);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var data = start.Compilation.GetTypeByMetadataName("DotFoundry.Tables.IDataContext");
            var locking = start.Compilation.GetTypeByMetadataName("DotFoundry.Tables.QueryLocking");
            var entity = start.Compilation.GetTypeByMetadataName("DotFoundry.Tables.TableEntity");
            var subscriber = start.Compilation.GetTypeByMetadataName("DotFoundry.Events.EventSubscriberAttribute");
            var tableEvent = start.Compilation.GetTypeByMetadataName("DotFoundry.Events.TableEvent");
            if (data is null) return;
            start.RegisterOperationAction(operation => Analyze(operation, data, locking, entity, subscriber, tableEvent), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol data, INamedTypeSymbol? locking, INamedTypeSymbol? entity, INamedTypeSymbol? subscriber, INamedTypeSymbol? tableEvent)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        if (method.Name == "CommitAsync" && SymbolEqualityComparer.Default.Equals(method.ContainingType, data)
            && context.ContainingSymbol is IMethodSymbol container && SavingContext(container, entity, subscriber, tableEvent) is { } where)
        {
            context.ReportDiagnostic(Diagnostic.Create(CommitInsideSave, invocation.Syntax.GetLocation(), where));
            return;
        }
        if (locking is not null && Aggregates.Contains(method.Name) && method.IsExtensionMethod && invocation.Arguments.Length > 0 && Locked(invocation.Arguments[0].Value, locking))
            context.ReportDiagnostic(Diagnostic.Create(ForUpdateOnAggregate, invocation.Syntax.GetLocation(), method.Name.Replace("Async", "")));
    }

    /// <summary>The saving hook or subscriber, for the message; null if the method is neither.</summary>
    private static string? SavingContext(IMethodSymbol method, INamedTypeSymbol? entity, INamedTypeSymbol? subscriber, INamedTypeSymbol? tableEvent)
    {
        // A lambda or local function inside the method counts as the containing method.
        while (method.MethodKind is MethodKind.AnonymousFunction or MethodKind.LocalFunction && method.ContainingSymbol is IMethodSymbol outer)
            method = outer;
        if (entity is not null && method.IsOverride && Hooks.Contains(method.Name))
        {
            for (var overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
                if (SymbolEqualityComparer.Default.Equals(overridden.ContainingType, entity)) return method.Name;
        }
        // The rules and reactions of IValidations / IPageValidations run inside a field validation or a save.
        if (method is { IsStatic: true, Name: "Validations", Parameters.Length: 1 }
            && method.Parameters[0].Type is INamedTypeSymbol { Name: "ValidationBuilder", ContainingNamespace: { Name: "Tables", ContainingNamespace.Name: "DotFoundry" } })
            return "Validations";
        if (subscriber is null || tableEvent is null) return null;
        foreach (var attribute in method.GetAttributes())
        {
            if (!TableObjectsAnalyzer.IsAttribute(attribute, subscriber)) continue;
            if (attribute.ConstructorArguments.Length == 1 && SymbolEqualityComparer.Default.Equals(attribute.ConstructorArguments[0].Type, tableEvent))
                return $"a table event subscriber ({method.Name})";
        }
        return null;
    }

    /// <summary>Whether the query goes through <c>ForUpdate()</c> in its method chain.</summary>
    private static bool Locked(IOperation? value, INamedTypeSymbol locking)
    {
        while (value is not null)
        {
            while (value is IConversionOperation conversion) value = conversion.Operand;
            if (value is not IInvocationOperation call) return false;
            if (call.TargetMethod.Name == "ForUpdate" && SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, locking)) return true;
            value = call.Instance ?? (call.Arguments.Length > 0 ? call.Arguments[0].Value : null);
        }
        return false;
    }
}
