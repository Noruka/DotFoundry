using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// Extensible enums, the checks possible without loading the model. DF0170: an <c>ExtensibleEnum&lt;T&gt;</c> is a sealed
/// class that passes itself as <c>T</c> and its values are <c>public static readonly</c> fields. DF0173: a class with
/// <c>[ExtendsEnum]</c> is static and extends an <c>ExtensibleEnum</c>. Ordinal and name clashes (DF0171, DF0172) depend
/// on what is installed and only <c>MetadataCompiler</c> sees them.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExtensibleEnumAnalyzer : DiagnosticAnalyzer
{
    private const string ExtensibleEnumName = "DotFoundry.Tables.ExtensibleEnum<T>";
    private const string ExtendsEnumName = "DotFoundry.Tables.ExtendsEnumAttribute";

    public static readonly DiagnosticDescriptor InvalidValue = new(
        "DF0170", "Invalid extensible enum", "{0}", "DotFoundry", DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "An ExtensibleEnum<T> is a sealed class that derives from ExtensibleEnum of itself; each value is a public static readonly field assigned Value(ordinal).");

    public static readonly DiagnosticDescriptor InvalidExtension = new(
        "DF0173", "Invalid enum extension", "{0}", "DotFoundry", DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "A class with [ExtendsEnum] is a static class that adds public static readonly values to an ExtensibleEnum of another extension.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(InvalidValue, InvalidExtension);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class) return;
        var location = type.Locations.FirstOrDefault() ?? Location.None;

        if (ExtensibleBase(type) is { } extensibleBase)
        {
            if (!SymbolEqualityComparer.Default.Equals(extensibleBase.TypeArguments[0], type))
                context.ReportDiagnostic(Diagnostic.Create(InvalidValue, location, $"Extensible enum '{type.Name}' must derive from ExtensibleEnum<{type.Name}>."));
            else if (!type.IsSealed && !type.IsAbstract)
                context.ReportDiagnostic(Diagnostic.Create(InvalidValue, location, $"Extensible enum '{type.Name}' must be a sealed class."));
            CheckValues(context, type, type);
        }

        var extends = type.GetAttributes().FirstOrDefault(a => a.AttributeClass is { IsGenericType: true } generic && generic.BaseType?.ToDisplayString() == ExtendsEnumName);
        if (extends is null) return;
        if (!type.IsStatic)
            context.ReportDiagnostic(Diagnostic.Create(InvalidExtension, location, $"'{type.Name}' has [ExtendsEnum] and must be a static class."));
        if (extends.AttributeClass!.TypeArguments.FirstOrDefault() is not INamedTypeSymbol target) return;
        if (ExtensibleBase(target) is null)
            context.ReportDiagnostic(Diagnostic.Create(InvalidExtension, location,
                $"'{type.Name}' extends {target.Name}, which is not an ExtensibleEnum; only an ExtensibleEnum can be extended (a C# enum is a closed set)."));
        else
            CheckValues(context, type, target);
    }

    /// <summary>The fields of the enum type declared in <paramref name="declarer"/>: <c>public static readonly</c>.</summary>
    private static void CheckValues(SymbolAnalysisContext context, INamedTypeSymbol declarer, INamedTypeSymbol enumType)
    {
        foreach (var field in declarer.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsImplicitlyDeclared || !SymbolEqualityComparer.Default.Equals(field.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated), enumType)) continue;
            if (field.DeclaredAccessibility != Accessibility.Public || !field.IsStatic || !field.IsReadOnly)
                context.ReportDiagnostic(Diagnostic.Create(InvalidValue, field.Locations.FirstOrDefault() ?? Location.None,
                    $"Value '{declarer.Name}.{field.Name}' of {enumType.Name} must be public static readonly."));
        }
    }

    private static INamedTypeSymbol? ExtensibleBase(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (current.IsGenericType && current.OriginalDefinition.ToDisplayString() == ExtensibleEnumName)
                return current;
        return null;
    }
}
