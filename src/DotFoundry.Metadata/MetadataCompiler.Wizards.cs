using DotFoundry.Pages;
using DotFoundry.Tables;

namespace DotFoundry.Metadata;

/// <summary>
/// Asistentes (<see cref="WizardPage{TState}"/>) y diarios (<see cref="WorksheetPage{TLine}"/>), 03/12/2026, punto 4.5 del
/// repaso. Códigos <c>DF0220</c>–<c>DF0224</c>, sin regla en el analizador.
/// </summary>
public static partial class MetadataCompiler
{
    /// <summary>
    /// El estado es una tabla virtual sin origen (<c>DF0220</c>); el asistente tiene pasos con caption distinto, no es
    /// público ni tiene acciones ni subpáginas (<c>DF0221</c>); cada paso tiene campos o texto y un campo sale una sola vez,
    /// sin ser de sistema ni obsoleto (<c>DF0222</c>).
    /// </summary>
    private static void ValidateWizards(IEnumerable<PageMetadata> pages, IReadOnlyList<ExtensionMetadata> extensions, List<MetadataError> errors)
    {
        var wizards = pages.Where(p => p.Kind == PageKind.Wizard).ToList();
        if (wizards.Count == 0) return;
        // Los orígenes de tablas virtuales de todas las extensiones: un estado con origen no es un estado en memoria.
        var sourced = extensions.SelectMany(e => SafeTypes(e.Assembly))
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Select(SourcedTable)
            .OfType<Type>()
            .ToHashSet();
        foreach (var page in wizards)
        {
            void Error(string code, string message) => errors.Add(new(code, $"Wizard '{page.ClrType.Name}' {message}.", page.Name));
            if (!page.Table.IsVirtual)
                Error(MetadataErrorCodes.InvalidWizardState, $"keeps its state in {page.Table.ClrType.Name}, which is not a virtual table; declare it with [Table(\"…\", Type = TableType.Virtual)]");
            else if (sourced.Contains(page.Table.ClrType))
                Error(MetadataErrorCodes.InvalidWizardState, $"keeps its state in {page.Table.ClrType.Name}, which has a TableSource; the state of a wizard lives only in memory");

            var wizard = page.Layout.Wizard!;
            if (wizard.Steps.Count == 0)
                Error(MetadataErrorCodes.InvalidWizard, "has no steps; add them with wizard.Step(…)");
            foreach (var duplicate in wizard.Steps.GroupBy(s => s.Caption, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Error(MetadataErrorCodes.InvalidWizard, $"has two steps called '{duplicate.Key}'");
            if (page.IsPublic || page.IsEmbeddable)
                Error(MetadataErrorCodes.InvalidWizard, "cannot be public or embedded");
            if (page.Actions.Count > 0)
                Error(MetadataErrorCodes.InvalidWizard, $"has page actions ({string.Join(", ", page.Actions.Select(a => a.Name))}); a wizard only has Back, Next and Finish");
            if (page.Layout.Parts.Count > 0)
                Error(MetadataErrorCodes.InvalidWizard, "has subpages or FactBoxes");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var step in wizard.Steps)
            {
                if (step.Fields.Count == 0 && step.Texts.Count == 0)
                    Error(MetadataErrorCodes.InvalidWizardStep, $"has step '{step.Caption}' without fields or text");
                foreach (var layout in step.Fields)
                {
                    var field = page.Table.FindField(layout.Property);
                    if (field is null) continue; // ya es un error de campo de la página
                    if (!seen.Add(field.Key))
                        Error(MetadataErrorCodes.InvalidWizardStep, $"shows '{field.Key}' twice (step '{step.Caption}'); a field goes in one step");
                    else if (field.IsSystem || field.Obsolete is not null)
                        Error(MetadataErrorCodes.InvalidWizardStep, $"shows '{field.Key}' in step '{step.Caption}', which is a system or obsolete field");
                }
            }
        }
    }

    /// <summary>La tabla de un <c>TableSource&lt;T&gt;</c>, o null si el tipo no es un origen.</summary>
    private static Type? SourcedTable(Type type)
    {
        for (var t = type.BaseType; t is not null; t = t.BaseType)
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(TableSource<>))
                return t.GetGenericArguments()[0];
        return null;
    }

    /// <summary>
    /// El lote es un campo de la clave de la línea relacionado con la tabla de lotes, de clave de un campo (<c>DF0223</c>); el
    /// resto de la clave lo da un autoincremental o una columna editable, <c>PerUser</c> va sobre un <c>[UserCode]</c> y el
    /// diario no tiene ficha ni es de una tabla virtual (<c>DF0224</c>).
    /// </summary>
    private static void ValidateWorksheets(IEnumerable<PageMetadata> pages, List<MetadataError> errors)
    {
        foreach (var page in pages.Where(p => p.Kind == PageKind.Worksheet))
        {
            void Error(string code, string message) => errors.Add(new(code, $"Worksheet '{page.ClrType.Name}' {message}.", page.Name));
            var sheet = page.Layout.Worksheet!;
            var table = page.Table;
            if (table.IsVirtual || table.IsQuery)
                Error(MetadataErrorCodes.InvalidWorksheet, $"is over {table.ClrType.Name}, which is not stored in PostgreSQL; the lines of a worksheet are rows of a table");
            if (page.Layout.CardPageType is not null || page.Layout.OpensCard is not null)
                Error(MetadataErrorCodes.InvalidWorksheet, "opens a card; the lines of a worksheet are written in the grid");

            FieldMetadata? batch = null;
            if (sheet.BatchField is { } batchProperty)
            {
                batch = table.FindField(batchProperty);
                if (batch is null || !batch.IsKey)
                    Error(MetadataErrorCodes.InvalidWorksheetBatch, $"uses '{batchProperty.Name}' as its batch, which is not a key field of {table.ClrType.Name}");
                else if (batch.Relation is not { } relation || relation.Table.ClrType != sheet.BatchTable)
                    Error(MetadataErrorCodes.InvalidWorksheetBatch, $"uses '{batch.Key}' as its batch, which has no [TableRelation(typeof({sheet.BatchTable?.Name}))]");
                else if (relation.Table.BusinessKey.Count() != 1)
                    Error(MetadataErrorCodes.InvalidWorksheetBatch, $"keeps its batches in {relation.Table.ClrType.Name}, whose key has more than one field");
            }

            FieldMetadata? user = null;
            if (sheet.UserField is { } userProperty)
            {
                user = table.FindField(userProperty);
                if (user is null || !user.IsUserCode)
                    Error(MetadataErrorCodes.InvalidWorksheet, $"has PerUser on '{userProperty.Name}', which is not a [UserCode] field of {table.ClrType.Name}");
            }

            // La clave: el lote y el usuario los pone el diario; el resto, un autoincremental o una columna que se escribe.
            var columns = page.Layout.Columns.Where(c => !c.ReadOnly).Select(c => table.FindField(c.Property)).OfType<FieldMetadata>().ToHashSet();
            foreach (var key in table.KeyToFill.Where(k => k != batch && k != user && !columns.Contains(k)))
                Error(MetadataErrorCodes.InvalidWorksheet, $"cannot fill the key field '{key.Key}': make it [AutoIncrement] or show it as an editable column");
        }
    }
}
