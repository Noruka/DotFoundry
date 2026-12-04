using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>
/// DF0290: a dependency in <c>[assembly: Extension(Dependencies = …)]</c> is written <c>"id"</c> or
/// <c>"id&gt;=X.Y[.Z[.W]]"</c>, is not repeated and is not the extension itself. <c>MetadataCompiler</c> applies the
/// same rule (<c>ExtensionDependency.TryParse</c>).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExtensionDependenciesAnalyzer : DiagnosticAnalyzer
{
    public const string ExtensionAttributeName = "DotFoundry.Extensions.ExtensionAttribute";

    public static readonly DiagnosticDescriptor InvalidDependency = new(
        "DF0290", "Invalid extension dependency", "Dependency '{0}' {1}", "DotFoundry", DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "Write the extension id, optionally followed by >= and its minimum version (\"acme.customers>=1.2\"), once per dependency.");

    private static readonly Regex Syntax = new(@"^\s*[A-Za-z0-9._-]+\s*(>=\s*\d+(\.\d+){1,3}\s*)?$", RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(InvalidDependency);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSemanticModelAction(Analyze);
    }

    private static void Analyze(SemanticModelAnalysisContext context)
    {
        // Only the assembly attributes written in this file, so the warning shows up while editing instead of at the end.
        foreach (var attribute in context.SemanticModel.Compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != ExtensionAttributeName
                || attribute.ApplicationSyntaxReference?.SyntaxTree != context.SemanticModel.SyntaxTree) continue;
            var id = attribute.ConstructorArguments.Length > 0 ? attribute.ConstructorArguments[0].Value as string : null;
            var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? Location.None;
            var dependencies = attribute.NamedArguments.FirstOrDefault(a => a.Key == "Dependencies").Value;
            if (dependencies.Kind != TypedConstantKind.Array || dependencies.IsNull) continue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in dependencies.Values)
            {
                var text = value.Value as string ?? string.Empty;
                if (!Syntax.IsMatch(text))
                {
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, location, text, "is not 'id' or 'id>=X.Y' with 2 to 4 numbers"));
                    continue;
                }
                var dependencyId = text.Split(new[] { ">=" }, StringSplitOptions.None)[0].Trim();
                if (string.Equals(dependencyId, id, StringComparison.OrdinalIgnoreCase))
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, location, text, "is the extension itself"));
                else if (!seen.Add(dependencyId))
                    context.ReportDiagnostic(Diagnostic.Create(InvalidDependency, location, text, "is declared twice"));
            }
        }
    }
}
