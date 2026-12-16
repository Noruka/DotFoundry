using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// Icons. Every property or parameter marked <c>[IconName]</c> (<c>PageAction.Icon</c>, <c>.Icon(…)</c> of widgets,
/// diagrams and wizard steps…) takes a constant of an icon catalog: <c>Icon</c> (the built-in icons) or the
/// <c>ExtensionIcons</c> class of this extension or of one it references. DF0480: a constant value that is none of them.
/// DF0481: a valid icon written as text instead of its constant (the code fix replaces it).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class IconAnalyzer : DiagnosticAnalyzer
{
    private const string IconNameAttributeName = "DotFoundry.Pages.IconNameAttribute";
    private const string IconCatalogAttributeName = "DotFoundry.Pages.IconCatalogAttribute";
    private const string ExtensionAttributeName = "DotFoundry.Extensions.ExtensionAttribute";

    /// <summary>Diagnostic property with the constant that replaces the text (<c>global::DotFoundry.Pages.Icon.Check</c>).</summary>
    public const string ConstantProperty = "Constant";

    public static readonly DiagnosticDescriptor UnknownIcon = new(
        "DF0480", "Unknown icon", "{0}", "DotFoundry", DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "An icon is a constant of Icon (the built-in icons, Icon.ShoppingCart) or of ExtensionIcons (the SVG files in an extension's Icons/ folder).");

    public static readonly DiagnosticDescriptor IconAsText = new(
        "DF0481", "Icon written as text", "Use {0} instead of \"{1}\"", "DotFoundry", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        description: "Icons are written with their constant, so that a misspelled or removed icon fails to compile.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(UnknownIcon, IconAsText);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var marker = start.Compilation.GetTypeByMetadataName(IconNameAttributeName);
            if (marker is null) return;
            var catalog = start.Compilation.GetTypeByMetadataName(IconCatalogAttributeName);
            var known = KnownIcons(start.Compilation, catalog);
            start.RegisterSyntaxNodeAction(c => AnalyzeAttributeArgument(c, marker, known), SyntaxKind.AttributeArgument);
            start.RegisterSyntaxNodeAction(c => AnalyzeArgument(c, marker, known), SyntaxKind.Argument);
            start.RegisterSyntaxNodeAction(c => AnalyzeAssignment(c, marker, known), SyntaxKind.SimpleAssignmentExpression);
        });
    }

    /// <summary>Icon name → the constant that declares it, from the catalogs this compilation can see.</summary>
    private static Dictionary<string, string> KnownIcons(Compilation compilation, INamedTypeSymbol? catalog)
    {
        var known = new Dictionary<string, string>(System.StringComparer.Ordinal);
        if (catalog is null) return known;
        var assemblies = new List<IAssemblySymbol> { compilation.Assembly };
        assemblies.AddRange(compilation.SourceModule.ReferencedAssemblySymbols.Where(a =>
            a.Name == "DotFoundry.Sdk" || a.GetAttributes().Any(x => x.AttributeClass?.ToDisplayString() == ExtensionAttributeName)));
        foreach (var assembly in assemblies)
        {
            foreach (var type in Types(assembly.GlobalNamespace))
            {
                if (!type.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, catalog))) continue;
                var typeName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
                {
                    if (field.IsConst && field.DeclaredAccessibility == Accessibility.Public && field.ConstantValue is string value && !known.ContainsKey(value))
                        known[value] = typeName + "." + field.Name;
                }
            }
        }
        return known;
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers()) yield return type;
        foreach (var child in ns.GetNamespaceMembers())
            foreach (var type in Types(child)) yield return type;
    }

    private static void AnalyzeAttributeArgument(SyntaxNodeAnalysisContext context, INamedTypeSymbol marker, Dictionary<string, string> known)
    {
        var argument = (AttributeArgumentSyntax)context.Node;
        ISymbol? target = null;
        if (argument.NameEquals is not null)
            target = context.SemanticModel.GetSymbolInfo(argument.NameEquals.Name, context.CancellationToken).Symbol;
        else if (argument.NameColon is not null)
            target = context.SemanticModel.GetSymbolInfo(argument.NameColon.Name, context.CancellationToken).Symbol;
        Check(context, target, argument.Expression, marker, known);
    }

    private static void AnalyzeArgument(SyntaxNodeAnalysisContext context, INamedTypeSymbol marker, Dictionary<string, string> known)
    {
        var argument = (ArgumentSyntax)context.Node;
        if (context.SemanticModel.GetOperation(argument, context.CancellationToken) is not IArgumentOperation operation) return;
        Check(context, operation.Parameter, argument.Expression, marker, known);
    }

    private static void AnalyzeAssignment(SyntaxNodeAnalysisContext context, INamedTypeSymbol marker, Dictionary<string, string> known)
    {
        var assignment = (AssignmentExpressionSyntax)context.Node;
        var target = context.SemanticModel.GetSymbolInfo(assignment.Left, context.CancellationToken).Symbol;
        Check(context, target, assignment.Right, marker, known);
    }

    private static void Check(SyntaxNodeAnalysisContext context, ISymbol? target, ExpressionSyntax expression, INamedTypeSymbol marker, Dictionary<string, string> known)
    {
        if (target is not (IPropertySymbol or IParameterSymbol)) return;
        if (!target.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, marker))) return;
        var constant = context.SemanticModel.GetConstantValue(expression, context.CancellationToken);
        if (!constant.HasValue || constant.Value is not string value) return;

        if (known.TryGetValue(value, out var member))
        {
            if (expression.IsKind(SyntaxKind.StringLiteralExpression))
                context.ReportDiagnostic(Diagnostic.Create(IconAsText, expression.GetLocation(),
                    ImmutableDictionary<string, string?>.Empty.Add(ConstantProperty, member), ShortName(member), value));
            return;
        }
        var message = value.Contains(":")
            ? $"'{value}' is not an icon of an extension this project references: extension icons come from the SVG files in Icons/, as constants of ExtensionIcons."
            : $"'{value}' is not an icon: use a constant of Icon (Icon.ShoppingCart) or of ExtensionIcons.";
        context.ReportDiagnostic(Diagnostic.Create(UnknownIcon, expression.GetLocation(), message));
    }

    /// <summary><c>global::DotFoundry.Pages.Icon.Check</c> → <c>Icon.Check</c>.</summary>
    private static string ShortName(string member)
    {
        var parts = member.Split('.');
        return parts.Length >= 2 ? parts[parts.Length - 2] + "." + parts[parts.Length - 1] : member;
    }
}
