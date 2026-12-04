using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotFoundry.Sdk.Analyzers;

/// <summary>Adds <c>[Table("snake_case")]</c> or <c>[Field("snake_case")]</c> derived from the name; supports "Fix all".</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(AddNameAttributeCodeFix)), Shared]
public sealed class AddNameAttributeCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(TableObjectsAnalyzer.TableWithoutName.Id, TableObjectsAnalyzer.FieldWithoutName.Id);

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null) return;
        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan);
            var declaration = node.FirstAncestorOrSelf<MemberDeclarationSyntax>(d => d is ClassDeclarationSyntax || d is PropertyDeclarationSyntax);
            if (declaration is null) continue;
            var isTable = diagnostic.Id == TableObjectsAnalyzer.TableWithoutName.Id;
            var name = SnakeCase.From(declaration is ClassDeclarationSyntax c ? c.Identifier.Text : ((PropertyDeclarationSyntax)declaration).Identifier.Text);
            var title = isTable ? $"Add [Table(\"{name}\")]" : $"Add [Field(\"{name}\")]";
            context.RegisterCodeFix(
                CodeAction.Create(title, ct => AddAttributeAsync(context.Document, root, declaration, isTable ? "Table" : "Field", name, ct), equivalenceKey: title),
                diagnostic);
        }
    }

    private static Task<Document> AddAttributeAsync(Document document, SyntaxNode root, MemberDeclarationSyntax declaration, string attributeName, string name, CancellationToken cancellationToken)
    {
        var attribute = SyntaxFactory.Attribute(SyntaxFactory.IdentifierName(attributeName))
            .WithArgumentList(SyntaxFactory.AttributeArgumentList(SyntaxFactory.SingletonSeparatedList(
                SyntaxFactory.AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(name))))));
        var list = SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(attribute));

        // The new attribute list takes over the declaration's leading trivia (indentation); the declaration keeps only a line break.
        var leading = declaration.GetLeadingTrivia();
        var indentation = leading.Reverse().TakeWhile(t => t.IsKind(SyntaxKind.WhitespaceTrivia)).Reverse().ToSyntaxTriviaList();
        var updated = declaration
            .WithLeadingTrivia(SyntaxFactory.TriviaList(SyntaxFactory.ElasticCarriageReturnLineFeed).AddRange(indentation))
            .WithAttributeLists(declaration.AttributeLists.Insert(0, list.WithLeadingTrivia(leading)));
        var newRoot = root.ReplaceNode(declaration, updated);
        newRoot = EnsureUsing(newRoot);
        return Task.FromResult(document.WithSyntaxRoot(newRoot));
    }

    private static SyntaxNode EnsureUsing(SyntaxNode root)
    {
        if (root is not CompilationUnitSyntax unit) return root;
        if (unit.Usings.Any(u => u.Name?.ToString() == "DotFoundry.Tables")) return root;
        if (unit.Members.OfType<BaseNamespaceDeclarationSyntax>().Any(ns => ns.Usings.Any(u => u.Name?.ToString() == "DotFoundry.Tables"))) return root;
        return unit.AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("DotFoundry.Tables")).WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed));
    }
}
