using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// Suggests a <c>[ToolTip]</c> for every field of a table or table extension that has none (<c>DF0580</c>). Info only:
/// it shows in the editor and never fails a build.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FieldToolTipAnalyzer : DiagnosticAnalyzer
{
    private const string ToolTipAttributeName = "DotFoundry.Tables.ToolTipAttribute";
    private const string NotMappedAttributeName = "System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute";

    public static readonly DiagnosticDescriptor MissingToolTip = new(
        "DF0580", "Table field without a tooltip", "Field '{0}' has no [ToolTip]: a short explanation helps users on every page that shows it, and API clients", "DotFoundry", DiagnosticSeverity.Info, isEnabledByDefault: true,
        description: "[ToolTip(\"…\")] explains a field when the pointer rests on its caption or column header, on every page, and describes the property in the API's $metadata.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(MissingToolTip);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var tableEntity = start.Compilation.GetTypeByMetadataName(TableObjectsAnalyzer.TableEntityName);
            var tableExtension = start.Compilation.GetTypeByMetadataName(TableObjectsAnalyzer.TableExtensionName);
            var toolTip = start.Compilation.GetTypeByMetadataName(ToolTipAttributeName);
            var notMapped = start.Compilation.GetTypeByMetadataName(NotMappedAttributeName);
            var queryRow = start.Compilation.GetTypeByMetadataName("DotFoundry.Queries.QueryRow");
            if (tableEntity is null || toolTip is null) return;
            start.RegisterSymbolAction(symbol =>
            {
                var type = (INamedTypeSymbol)symbol.Symbol;
                if (type.TypeKind != TypeKind.Class || type.IsAbstract || !Inherits(type, tableEntity) || (queryRow is not null && Inherits(type, queryRow))) return;
                foreach (var member in type.GetMembers().OfType<IPropertySymbol>())
                {
                    if (member.DeclaredAccessibility != Accessibility.Public || member.IsStatic || member.IsIndexer || member.SetMethod is null || member.GetMethod is null) continue;
                    if (SymbolEqualityComparer.Default.Equals(member.ContainingType, tableEntity) || SymbolEqualityComparer.Default.Equals(member.ContainingType, tableExtension)) continue;
                    var attributes = member.GetAttributes();
                    if (attributes.Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, notMapped) || SymbolEqualityComparer.Default.Equals(a.AttributeClass, toolTip))) continue;
                    symbol.ReportDiagnostic(Diagnostic.Create(MissingToolTip, member.Locations[0], member.Name));
                }
            }, SymbolKind.NamedType);
        });
    }

    private static bool Inherits(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, baseType)) return true;
        return false;
    }
}
