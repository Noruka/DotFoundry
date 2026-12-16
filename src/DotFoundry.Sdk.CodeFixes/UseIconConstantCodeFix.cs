using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Simplification;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>Replaces an icon written as text with its constant (<c>"check"</c> → <c>Icon.Check</c>); supports "Fix all".</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UseIconConstantCodeFix)), Shared]
public sealed class UseIconConstantCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(IconAnalyzer.IconAsText.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null) return;
        foreach (var diagnostic in context.Diagnostics)
        {
            if (!diagnostic.Properties.TryGetValue(IconAnalyzer.ConstantProperty, out var constant) || constant is null) continue;
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var title = "Use the icon constant";
            context.RegisterCodeFix(CodeAction.Create(title, _ =>
            {
                var replacement = SyntaxFactory.ParseExpression(constant)
                    .WithTriviaFrom(node)
                    .WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation);
                return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(node, replacement)));
            }, equivalenceKey: title), diagnostic);
        }
    }
}
